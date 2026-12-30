using System.Diagnostics;
using DotnetBash;

public static class RemoteModule
{
    public static async Task<int> ProcessModuleCommandAsync(string[] args)
    {
        if (args is ["setup", .. var shares] && shares.All(s => s is "home" or "internet"))
            return await SetUpAsync(shares.Contains("home"), shares.Contains("internet"));

        if (args is not [])
        {
            ConsoleBuffer.WriteBufferLine("Remote Usage:");
            ConsoleBuffer.WriteBufferLine("remote: Show how to reach this machine from anywhere, through Tailscale");
            ConsoleBuffer.WriteBufferLine("sudo remote setup [home] [internet]: Set that up. Shows a link and a QR code to log in with. Your other devices can then");
            ConsoleBuffer.WriteBufferLine("    also use through this machine: home, everything else in its network; internet, its internet connection");
            ConsoleBuffer.WriteBufferLine("-h, --help: Display this help message");
            ConsoleBuffer.WriteBufferLine("The Remote access page of the web app does the same. For everything else, there is Tailscale's own command: tailscale");
            return args is ["--help"] ? 0 : 1;
        }

        var status = await new RemoteManager(new BashExecutor()).GetAsync();
        // Not through the console buffer, which gives some characters a meaning.
        Console.WriteLine(status.State switch
        {
            RemoteState.NotInstalled => "Not set up. Do that on the Remote access page of the web app, or with: sudo remote setup",
            RemoteState.Installing => "Tailscale is being installed.",
            RemoteState.NeedsLogin => status.LoginUrl is { } url ? $"Log in to add this machine: {url}" : "This machine isn't logged in. Do that on the Remote access page of the web app, or with: sudo remote setup",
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

    private static async Task<int> SetUpAsync(bool home, bool internet)
    {
        if (!Environment.IsPrivilegedProcess)
        {
            ConsoleBuffer.WriteBufferLine("That needs administrator rights: sudo remote setup");
            return 1;
        }
        var remote = new RemoteManager(new BashExecutor());
        var state = (await remote.GetAsync()).State;
        if (state is not (RemoteState.NotInstalled or RemoteState.NeedsLogin))
        {
            ConsoleBuffer.WriteBufferLine("It is set up already.");
            return await ProcessModuleCommandAsync([]);
        }
        if (state == RemoteState.NotInstalled)
        {
            ConsoleBuffer.WriteBufferLine("Installing Tailscale from its makers' own package source. This takes a minute...");
            await remote.InstallAsync();
        }
        string[] options = await remote.PrepareAsync(home, internet);
        // Shows the link and the QR code itself, and waits until somebody has logged in.
        using var up = Process.Start(new ProcessStartInfo("tailscale", ["up", "--qr", .. options]) { UseShellExecute = false })
            ?? throw new InvalidOperationException("Tailscale didn't start.");
        await up.WaitForExitAsync();
        if (up.ExitCode != 0)
            return 1;
        var status = await remote.GetAsync();
        if (status.LoginEnds is not null || status.NeedsApproval)
        {
            ConsoleBuffer.WriteBufferLine();
            ConsoleBuffer.WriteBufferLine($"Almost done. Allow this at {RemoteManager.PageOf(status)}");
            if (status.LoginEnds is not null)
                ConsoleBuffer.WriteBufferLine("  In the ... menu: Disable key expiry. Otherwise, this machine has to log in again after a while.");
            if (status.HomeWaits)
                ConsoleBuffer.WriteBufferLine($"  On the machine's own page: Subnets, Edit, and tick {status.HomeNetwork}");
            if (status.ExitWaits)
                ConsoleBuffer.WriteBufferLine("  In the ... menu: Edit exit node, and tick Allow exit node routing");
            ConsoleBuffer.WriteBufferLine();
        }
        return await ProcessModuleCommandAsync([]);
    }
}
