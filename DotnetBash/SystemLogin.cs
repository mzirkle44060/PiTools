using System.Runtime.Versioning;
using System.Text.RegularExpressions;

namespace DotnetBash;

public sealed record LoginRequest(string User, string Password, string RemoteHost);

/// <param name="AdminTicket">For accounts that may use sudo: what <see cref="ServiceHelper"/> asks for. Otherwise null.</param>
/// <param name="UserTicket">For everybody: what <see cref="ClaudeHelper"/> asks for. The other helpers only take one of an admin.</param>
public sealed record LoginResult(bool Accepted, string? AdminTicket, string? UserTicket = null);

/// <summary>
/// Lets a program without any rights check a login with the machine's own accounts. A helper that runs as root does the
/// checking, and only answers yes or no.
/// </summary>
public static partial class SystemLogin
{
    private const string SocketPath = "/run/webdevkit-login.sock";
    private const string PamService = "webdevkit";

    /// <summary>How long a login should last.</summary>
    [SupportedOSPlatform("linux")]
    public static TimeSpan Lifetime => DotnetBash.AdminTicket.Lifetime;

    /// <summary>Asks the helper. For the program without rights.</summary>
    public static Task<LoginResult> CheckAsync(LoginRequest request, CancellationToken cancellationToken = default) =>
        HelperSocket.AskAsync<LoginRequest, LoginResult>(
            SocketPath, request, TimeSpan.FromSeconds(20), cancellationToken);

    /// <summary>Answers one question. For the helper, which runs as root.</summary>
    [SupportedOSPlatform("linux")]
    public static async Task AnswerAsync(Stream input, Stream output, ICommandRunner runner)
    {
        var request = await HelperSocket.ReadRequestAsync<LoginRequest>(input);
        await HelperSocket.ReplyAsync(output,
            request is null ? new LoginResult(false, null) : await DecideAsync(request, runner));
    }

    /// <summary>Whether an account may use sudo.</summary>
    internal static async Task<bool> IsAdminAsync(string user, ICommandRunner runner)
    {
        var groups = await runner.RunAsync("id", ["-Gn", "--", user]);
        return groups.Success && groups.StandardOutput.Split([' ', '\n']).Contains("sudo");
    }

    [SupportedOSPlatform("linux")]
    private static async Task<LoginResult> DecideAsync(LoginRequest request, ICommandRunner runner)
    {
        if (request is not { User: string user, Password: { Length: > 0 } password, RemoteHost: string host }
            || !AccountName().IsMatch(user) || password.Contains('\0') || host.Contains('\0')
            || !PamAuthenticator.Check(PamService, user, password, host))
            return new LoginResult(false, null);

        return new LoginResult(true, await IsAdminAsync(user, runner) ? DotnetBash.AdminTicket.Create(user) : null, DotnetBash.AdminTicket.Create(user));
    }

    [GeneratedRegex(@"^[A-Za-z_][A-Za-z0-9_.-]{0,31}\z")]
    private static partial Regex AccountName();
}
