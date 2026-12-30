namespace DotnetBash;

/// <param name="On">Whether it is meant to run, now and after every restart.</param>
/// <param name="Answering">Whether the web app answers requests.</param>
/// <param name="Addresses">Where to open it from other machines.</param>
public sealed record WebDevKitStatus(bool On, bool Answering, IReadOnlyList<string> Addresses);

/// <summary>Controls WebDevKit, the service that hosts the DotnetLinuxWeb app.</summary>
public sealed class WebDevKitManager(ICommandRunner runner)
{
    /// <summary>Only sends browsers on to <see cref="HttpsPort"/>.</summary>
    public const int HttpPort = 5080;

    public const int HttpsPort = 5443;

    /// <summary>The certificate to trust on a PC. The same folder as in webdevkit.service.</summary>
    public const string CertificatePath = "/var/lib/webdevkit/" + WebCertificate.FileName;

    private const string Service = "webdevkit.service";

    /// <summary>Starts it, now and after every restart, and waits until it answers.</summary>
    /// <returns>False if it started but doesn't answer.</returns>
    public async Task<bool> TurnOnAsync(CancellationToken cancellationToken = default)
    {
        await RunAsync("Starting WebDevKit", ["systemctl", "enable", "--now", Service], cancellationToken);

        for (int second = 0; second < 20; second++)
        {
            if (await AnswersAsync(cancellationToken))
                return true;
            await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken);
        }
        return false;
    }

    public Task TurnOffAsync(CancellationToken cancellationToken = default) =>
        RunAsync("Stopping WebDevKit", ["systemctl", "disable", "--now", Service], cancellationToken);

    public async Task<WebDevKitStatus> GetStatusAsync(CancellationToken cancellationToken = default)
    {
        // Prints "enabled" or "disabled", and fails for the latter.
        var enabled = await runner.RunAsync("systemctl", ["is-enabled", Service], cancellationToken: cancellationToken);
        bool on = enabled.StandardOutput.Trim() == "enabled";
        return new WebDevKitStatus(on, on && await AnswersAsync(cancellationToken), GetAddresses());
    }

    private static async Task<bool> AnswersAsync(CancellationToken cancellationToken)
    {
        // A machine set up to use a proxy must not ask it for its own address.
        // Being sent on to HTTPS counts as an answer.
        using var handler = new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false };
        using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(5) };
        try
        {
            using var response = await client.GetAsync($"http://127.0.0.1:{HttpPort}/", cancellationToken);
            return (int)response.StatusCode < 500;
        }
        catch (Exception ex) when (ex is HttpRequestException
            || ex is TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            return false;
        }
    }

    private static List<string> GetAddresses() =>
        WebCertificate.LocalAddresses().Select(a => $"https://{a}:{HttpsPort}").ToList();

    private async Task RunAsync(string action, string[] command, CancellationToken cancellationToken)
    {
        var result = await runner.RunAsync("sudo", command, cancellationToken: cancellationToken);
        result.EnsureSuccess(action);
    }
}
