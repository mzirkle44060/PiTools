using DotnetBash;

public static class UpdateModule
{
    public static async Task<int> ProcessModuleCommandAsync(string[] args)
    {
        var updates = new UpdateManager(new BashExecutor());
        bool change = args is ["check"] or ["install"] or ["install", "security"] or ["hold" or "release", _] or ["daily", "on" or "off"];
        if (args is not [] && !change)
        {
            DisplayUpdateHelp();
            return args is ["--help"] ? 0 : 1;
        }
        if (change && !Environment.IsPrivilegedProcess)
        {
            Console.Error.WriteLine($"This needs administrator rights. Use: sudo updates {string.Join(' ', args)}");
            return 1;
        }

        switch (args)
        {
            case ["check"]:
                ConsoleBuffer.WriteBufferLine("Asking the sources...");
                await updates.CheckAsync();
                return await ShowAsync(updates);
            case ["install", ..]:
                await updates.StartAsync(securityOnly: args.Length == 2);
                ConsoleBuffer.WriteBufferLine("The updates are installed in the background, also if you log out.");
                ConsoleBuffer.WriteBufferLine($"Watch with: tail -f {UpdateManager.LogPath}");
                return 0;
            case ["hold" or "release", var name]:
                await updates.HoldAsync(name, args[0] == "hold");
                ConsoleBuffer.WriteBufferLine(args[0] == "hold" ? $"{name} stays as it is." : $"{name} is updated with the others again.");
                return 0;
            case ["daily", var state]:
                await updates.SetDailyAsync(state == "on");
                ConsoleBuffer.WriteBufferLine(state == "on" ? "This machine looks for updates every day. It doesn't install any by itself." : "Off.");
                return 0;
            default:
                return await ShowAsync(updates);
        }
    }

    private static async Task<int> ShowAsync(UpdateManager updates)
    {
        var overview = await updates.GetAsync();
        // Not through the console buffer, which gives some characters a meaning.
        Console.WriteLine(overview.Report.Checked is { } time ? $"Last looked {HealthReader.FormatDuration(DateTimeOffset.Now - time)} ago" : "Look for updates first, with: sudo updates check");
        if (overview.Report.Problem is not null)
            Console.WriteLine($"Some sources couldn't be read: {overview.Report.Problem}");
        if (overview.Running)
            Console.WriteLine($"Updates are being installed now. Watch with: tail -f {UpdateManager.LogPath}");
        else if (overview.Report.LastRun is { } run)
            Console.WriteLine(run.Finished is null ? "The last installation was cut off. Start it again."
                : $"Last installed {run.Count} {HealthReader.FormatDuration(DateTimeOffset.Now - run.Finished.Value)} ago{(run.Problem is null ? "" : $". {run.Problem} See: {UpdateManager.LogPath}")}");
        if (!overview.Running)
        {
            Console.WriteLine();
            Console.WriteLine(overview.Waiting.Count == 0 ? "Nothing is waiting." : $"{overview.Waiting.Count} waiting:");
        }
        foreach (var package in overview.Waiting)
            Console.WriteLine($"  {(package.Security ? "security" : ""),-8}  {package.Name}  {(package.From is null ? "" : $"{package.From} -> ")}{package.To}");
        if (overview.Held.Count > 0)
            Console.WriteLine($"Held: {string.Join(", ", overview.Held)}");
        if (overview.Left.Count > 0)
            Console.WriteLine($"Only with other changes, see: sudo apt full-upgrade: {string.Join(", ", overview.Left)}");
        if (overview.Restart is not null)
            Console.WriteLine($"\nRestart needed. {overview.Restart}: sudo reboot");
        return 0;
    }

    private static void DisplayUpdateHelp()
    {
        ConsoleBuffer.WriteBufferLine("Updates Usage:");
        ConsoleBuffer.WriteBufferLine("updates: Show what is waiting, and whether a restart is needed");
        ConsoleBuffer.WriteBufferLine("sudo updates check: Look for new ones");
        ConsoleBuffer.WriteBufferLine("sudo updates install [security]: Install all of them, or only the security fixes. Services that are updated restart");
        ConsoleBuffer.WriteBufferLine("sudo updates hold <package>: Keep a package as it is");
        ConsoleBuffer.WriteBufferLine("sudo updates release <package>: Update it with the others again");
        ConsoleBuffer.WriteBufferLine("sudo updates daily <on|off>: Look every day. Nothing is installed by itself");
        ConsoleBuffer.WriteBufferLine("-h, --help: Display this help message");
    }
}
