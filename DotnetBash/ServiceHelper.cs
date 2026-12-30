using System.Runtime.Versioning;

namespace DotnetBash;

public enum ServiceAction { Log, Restart }

public sealed record ServiceRequest(string AdminTicket, ServiceAction Action, string Service);

/// <param name="Text">The log, or what went wrong.</param>
public sealed record ServiceReply(bool Done, string Text);

/// <summary>
/// Lets a program without any rights read the log of a service, or restart it, for an admin who logged in. A helper that
/// runs as root does it, and only for the services that this machine's configuration lists.
/// </summary>
public static class ServiceHelper
{
    private const string SocketPath = "/run/webdevkit-service.sock";
    private const int LogLines = 200;
    private const int MaxLogLength = 200_000;

    /// <summary>Asks the helper. For the program without rights.</summary>
    public static Task<ServiceReply> AskAsync(ServiceRequest request, CancellationToken cancellationToken = default) =>
        HelperSocket.AskAsync<ServiceRequest, ServiceReply>(SocketPath, request,
            // Some services take minutes to stop and start cleanly.
            request.Action == ServiceAction.Restart ? TimeSpan.FromMinutes(11) : TimeSpan.FromSeconds(30),
            cancellationToken);

    /// <summary>Handles one request. For the helper, which runs as root.</summary>
    /// <param name="allowed">The services that it may touch.</param>
    /// <param name="audit">Records who did what in the system log.</param>
    [SupportedOSPlatform("linux")]
    public static async Task AnswerAsync(
        Stream input, Stream output, ICommandRunner runner, IReadOnlyCollection<string> allowed, Action<string> audit)
    {
        var request = await HelperSocket.ReadRequestAsync<ServiceRequest>(input);
        await HelperSocket.ReplyAsync(output, request is { AdminTicket: string, Service: string }
            ? await HandleAsync(request, runner, allowed, audit)
            : new ServiceReply(false, "That request makes no sense."));
    }

    [SupportedOSPlatform("linux")]
    private static async Task<ServiceReply> HandleAsync(
        ServiceRequest request, ICommandRunner runner, IReadOnlyCollection<string> allowed, Action<string> audit)
    {
        string? user = await AdminTicket.CheckAdminAsync(request.AdminTicket, runner);
        if (user is null)
        {
            audit("Refused: not a valid admin login");
            return new ServiceReply(false, "Your admin login is no longer valid. Log out and in again.");
        }
        if (!allowed.Contains(request.Service))
        {
            audit($"Refused: {user} asked for a service that isn't listed");
            return new ServiceReply(false, "That service isn't one of those this machine is set up to manage.");
        }

        var services = new ServiceManager(runner);
        try
        {
            switch (request.Action)
            {
                case ServiceAction.Log:
                    string log = await services.GetLogAsync(request.Service, LogLines);
                    return new ServiceReply(true, log.Length <= MaxLogLength ? log : log[^MaxLogLength..]);

                case ServiceAction.Restart:
                    audit($"{user} restarts {request.Service}");
                    await services.RestartAsync(request.Service);
                    return new ServiceReply(true, "");

                default:
                    return new ServiceReply(false, "That request makes no sense.");
            }
        }
        catch (CommandFailedException ex)
        {
            audit(ex.Message);
            return new ServiceReply(false, ex.Message);
        }
    }
}
