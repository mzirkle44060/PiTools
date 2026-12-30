using DotnetBash;

public static class RemoteModule
{
    public static async Task<int> ProcessModuleCommandAsync(string[] args)
    {
        if (args is not [])
        {
            ConsoleBuffer.WriteBufferLine("Remote Usage:");
            ConsoleBuffer.WriteBufferLine("remote: Show how to reach this machine from anywhere, through Tailscale");
            ConsoleBuffer.WriteBufferLine("-h, --help: Display this help message");
            ConsoleBuffer.WriteBufferLine("Set it up on the Remote access page of the web app. For everything else, there is Tailscale's own command: tailscale");
            return args is ["--help"] ? 0 : 1;
        }

        var status = await new RemoteManager(new BashExecutor()).GetAsync();
        // Not through the console buffer, which gives some characters a meaning.
        Console.WriteLine(status.State switch
        {
            RemoteState.NotInstalled => "Not set up. Do that on the Remote access page of the web app: webdevkit",
            RemoteState.Installing => "Tailscale is being installed.",
            RemoteState.NeedsLogin => status.LoginUrl is { } url ? $"Log in to add this machine: {url}" : "This machine isn't logged in. Do that on the Remote access page of the web app.",
            RemoteState.Off => status.Problem ?? "Off. Turn it on on the Remote access page of the web app.",
            RemoteState.Connecting => "Connecting...",
            _ => $"Connected as {status.Name}, {string.Join(", ", status.Addresses ?? [])}"
        });
        if (status.State != RemoteState.Connected)
            return 1;
        Console.WriteLine($"  Web app: https://{status.Name}:{WebDevKitManager.HttpsPort}");
        if (status.LoginEnds is { } ends)
            Console.WriteLine($"  This machine has to log in again in {HealthReader.FormatDuration(ends - DateTimeOffset.Now)}");
        foreach (var device in status.Devices ?? [])
            Console.WriteLine($"  {device.Name,-24} {device.Address,-16} {(device.Online ? "online" : "offline")}");
        return 0;
    }
}
