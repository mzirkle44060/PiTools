using DotnetBash;

public static class WifiModule
{
    public static async Task<int> ProcessModuleCommandAsync(string[] args)
    {
        if (args.Length == 0)
        {
            DisplayWifiHelp();
            return 0;
        }

        var wifi = new WifiManager(new BashExecutor());
        // Lets a network name with spaces be typed without quotes.
        string name = string.Join(" ", args[1..]);

        switch (args[0].ToLowerInvariant())
        {
            case "-q":
                var connections = await wifi.GetConnectionsAsync();
                ConsoleBuffer.WriteBufferLine("Active:Name");
                ConsoleBuffer.DisplayPagedString(
                    string.Join('\n', connections.Select(c => $"{(c.Active ? "yes" : "no")}:{c.Name}")), ['\n'], 10);
                return 0;

            case "-s":
                ConsoleBuffer.WriteBufferLine("Scanning for Wi-Fi networks...");
                ConsoleBuffer.DisplayPagedString(await wifi.ScanAsync(), ['\n'], 10);
                return 0;

            case "-d":
                if (name.Length == 0)
                    return Usage("-d <ssid>");
                await wifi.DisconnectAsync(name);
                ConsoleBuffer.WriteBufferLine($"Disconnected from {name} successfully.");
                return 0;

            case "-c":
                if (name.Length == 0)
                    return Usage("-c <ssid>");
                ReportSwitch(name, await wifi.ConnectAsync(name));
                return 0;

            case "-n":
                if (args.Length != 3)
                    return Usage("-n <ssid> <credentials> (quote a value that contains spaces)");
                ReportSwitch(args[1], await wifi.ConnectNewAsync(args[1], args[2]));
                return 0;

            case "--keep":
                bool kept = await new NetworkUndo(new BashExecutor()).KeepAsync();
                ConsoleBuffer.WriteBufferLine(kept ? "Keeping this network." : "No network switch is waiting to be confirmed.");
                return kept ? 0 : 1;

            case "--signal":
                return await ShowSignalAsync(wifi);

            case "--powersave":
                return await PowerSavingAsync(wifi, name.ToLowerInvariant());

            case "-f":
                if (name.Length == 0)
                    return Usage("-f <ssid>");
                await wifi.ForgetAsync(name);
                ConsoleBuffer.WriteBufferLine($"Forgot {name} successfully.");
                return 0;

            case "--help":
                DisplayWifiHelp();
                return 0;

            default:
                ConsoleBuffer.WriteBufferLine($"Unknown command: {args[0]}");
                DisplayWifiHelp();
                return 1;
        }
    }

    private static void ReportSwitch(string name, string? previous)
    {
        ConsoleBuffer.WriteBufferLine($"Connected to {name} successfully.");
        if (previous is null)
            return;
        ConsoleBuffer.WriteBufferLine(
            $"Going back to {previous} in {NetworkUndo.ConfirmTime.TotalMinutes} minutes, in case you can't reach this machine any more.");
        ConsoleBuffer.WriteBufferLine("To stay on the new network, log in again if needed and run: wifi --keep");
    }

    private static async Task<int> ShowSignalAsync(WifiManager wifi)
    {
        if (await wifi.GetSignalAsync() is not { } signal)
        {
            ConsoleBuffer.WriteBufferLine("Wi-Fi is not connected.");
            return 1;
        }
        string quality = signal.Percent >= 70 ? "strong" : signal.Percent >= 45 ? "fair" : "weak";
        ConsoleBuffer.WriteBufferLine($"{signal.Ssid}: {signal.Percent}% ({quality}), {signal.Rate}, {signal.Frequency}");
        return 0;
    }

    private static async Task<int> PowerSavingAsync(WifiManager wifi, string setting)
    {
        switch (setting)
        {
            case "" when await wifi.GetSignalAsync() is null:
                // The adapter reports a default until it connects, not the setting it will use.
                ConsoleBuffer.WriteBufferLine("Wi-Fi is not connected, so there is no power saving setting to read.");
                return 1;
            case "":
                string state = await wifi.GetPowerSavingAsync() switch
                {
                    true => "Power saving is on. It can make Wi-Fi slow to respond or drop out.",
                    false => "Power saving is off.",
                    null => "There is no Wi-Fi adapter."
                };
                ConsoleBuffer.WriteBufferLine(state);
                return 0;
            case "on" or "off":
                bool applied = await wifi.SetPowerSavingAsync(setting == "on");
                ConsoleBuffer.WriteBufferLine(applied
                    ? $"Power saving is {setting}, and stays {setting} after a restart."
                    : $"Saved. Power saving will be {setting} the next time Wi-Fi connects.");
                return 0;
            default:
                return Usage("--powersave [on|off]");
        }
    }

    private static int Usage(string usage)
    {
        ConsoleBuffer.WriteBufferLine($"Usage: wifi {usage}");
        return 1;
    }

    private static void DisplayWifiHelp()
    {
        ConsoleBuffer.WriteBufferLine("Wi-Fi Module Usage:");
        ConsoleBuffer.WriteBufferLine("-h, --help\t\t:Display this help message");
        ConsoleBuffer.WriteBufferLine("-q\t\t\t:List all stored networks in the system. (complements -f)");
        ConsoleBuffer.WriteBufferLine("-s\t\t\t:Scan for available Wi-Fi networks");
        ConsoleBuffer.WriteBufferLine("-d <ssid>\t\t:Disconnect from the Wi-Fi network");
        ConsoleBuffer.WriteBufferLine("-c <ssid>\t\t:Connect to a known Wi-Fi network");
        ConsoleBuffer.WriteBufferLine("-n <ssid> <credentials>\t:New Connect to a Wi-Fi network");
        ConsoleBuffer.WriteBufferLine("-f <ssid>\t\t:Forget a Wi-Fi network.");
        ConsoleBuffer.WriteBufferLine("--keep\t\t\t:Stay on the network you just switched to with -c or -n");
        ConsoleBuffer.WriteBufferLine("--signal\t\t:Show the signal strength");
        ConsoleBuffer.WriteBufferLine("--powersave [on|off]\t:Show or change Wi-Fi power saving");
    }
}
