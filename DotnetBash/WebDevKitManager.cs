namespace DotnetBash;

/// <param name="On">Whether it is meant to run, now and after every restart.</param>
/// <param name="Answering">Whether the web app answers requests.</param>
/// <param name="Addresses">Where to open it from other machines.</param>
/// <param name="FromAnywhere">Where to open it through Tailscale, or null.</param>
public sealed record WebDevKitStatus(bool On, bool Answering, IReadOnlyList<string> Addresses, string? FromAnywhere = null);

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

    /// <summary>
    /// Also uses the usual ports of websites, 443 and 80, or stops that. The web app restarts, and goes on answering on its
    /// own port too.
    /// </summary>
    /// <param name="soon">Restarts it in a moment, so that it can still tell somebody that this worked.</param>
    /// <returns>What to know about it, or null.</returns>
    public async Task<string?> SetStandardPortsAsync(bool on, bool soon, CancellationToken cancellationToken = default)
    {
        string? note = null;
        if (on)
        {
            var open = await runner.RunAsync("sudo", ["ss", "-Htlnp"], cancellationToken: cancellationToken);
            open.EnsureSuccess("Reading the ports in use");
            if (FindUser(open.StandardOutput, WebAddress.StandardHttpsPort) is { } user)
                throw new InvalidOperationException($"Port 443 is in use by {user}. Nothing was changed.");
            if (FindUser(open.StandardOutput, WebAddress.StandardHttpPort) is { } other)
                note = $"Port 80 is in use by {other}, so write https:// in front of the address.";
            await RunAsync("Saving the ports", ["install", "-D", "-m", "644", "/dev/null", WebAddress.WantedPath], cancellationToken);
            // The app itself has to find it. What is secret in there has rights of its own.
            await RunAsync("Saving the ports", ["chmod", "755", Path.GetDirectoryName(WebAddress.WantedPath)!], cancellationToken);
        }
        else
            await RunAsync("Saving the ports", ["rm", "-f", "--", WebAddress.WantedPath], cancellationToken);

        // The firewall treats all ports of the web app the same. This does nothing if it is off.
        await RunAsync("Setting up the firewall", ["/opt/dotnet-linux-utils/DotnetLinuxUtils", "run-firewall"], cancellationToken);
        await RunAsync("Restarting WebDevKit", soon
            ? ["systemd-run", "--quiet", "--collect", "--on-active=2", "--timer-property=AccuracySec=100ms", "systemctl", "try-restart", Service]
            : ["systemctl", "try-restart", Service], cancellationToken);
        for (int second = 0; !soon && second < 20 && !await AnswersAsync(cancellationToken); second++)
            await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken);
        return note;
    }

    /// <summary>Returns the program that already waits at a port, or null if it is free or belongs to the web app.</summary>
    /// <param name="open">What "ss -Htlnp" says.</param>
    internal static string? FindUser(string open, int port)
    {
        foreach (string line in open.Split('\n'))
        {
            string[] fields = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (fields.Length < 4 || !fields[3].EndsWith($":{port}", StringComparison.Ordinal))
                continue;
            string program = line.Split('"') is [_, var name, ..] ? name : "another program";
            if (program != "DotnetLinuxWeb")
                return program;
        }
        return null;
    }

    public async Task<WebDevKitStatus> GetStatusAsync(CancellationToken cancellationToken = default)
    {
        // Prints "enabled" or "disabled", and fails for the latter.
        var enabled = await runner.RunAsync("systemctl", ["is-enabled", Service], cancellationToken: cancellationToken);
        bool on = enabled.StandardOutput.Trim() == "enabled";
        return new WebDevKitStatus(on, on && await AnswersAsync(cancellationToken), GetAddresses(),
            await new RemoteManager(runner).FindNameAsync(cancellationToken) is { } name ? WebAddress.For(name) : null);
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
        WebCertificate.LocalAddresses().Select(a => WebAddress.For($"{a}")).ToList();

    private async Task RunAsync(string action, string[] command, CancellationToken cancellationToken)
    {
        var result = await runner.RunAsync("sudo", command, cancellationToken: cancellationToken);
        result.EnsureSuccess(action);
    }
}
