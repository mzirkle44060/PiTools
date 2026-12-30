using DotnetBash;

public static class NetworkModule
{
    public static async Task<int> ProcessModuleCommandAsync(string[] args)
    {
        var runner = new BashExecutor();
        var ports = new PortManager(runner);
        switch (args)
        {
            case []:
                await ShowAsync(ports, runner);
                return 0;

            case ["keep"]:
                bool kept = await new NetworkUndo(runner).KeepAsync();
                ConsoleBuffer.WriteBufferLine(kept ? "Kept." : "No network change is waiting to be confirmed.");
                return kept ? 0 : 1;

            case ["auto", var port]:
                return await SetAsync(ports, port, PortSettings.Default);
            case ["fixed", var port, var address]:
                return await SetAsync(ports, port, new PortSettings(false, address, "", []));
            case ["fixed", var port, var address, var gateway, ..]:
                return await SetAsync(ports, port, new PortSettings(false, address, gateway, args[4..]));

            case ["dns", var port, _, ..]:
                var details = (await ports.GetAsync()).FirstOrDefault(p => p.Port.Name == port);
                if (details?.Settings is null)
                {
                    ConsoleBuffer.WriteBufferLine(details?.Locked ?? $"There is no network port {port}.");
                    return 1;
                }
                return await SetAsync(ports, port, details.Settings with { DnsServers = args[2..] is ["auto"] ? [] : args[2..] });

            default:
                DisplayNetworkHelp();
                return args is ["--help"] ? 0 : 1;
        }
    }

    private static async Task ShowAsync(PortManager ports, ICommandRunner runner)
    {
        foreach (var details in await ports.GetAsync())
        {
            var port = details.Port;
            ConsoleBuffer.WriteBufferLine($"{port.Name} ({(port.IsWifi ? "Wi-Fi" : "Ethernet")}): {(port.Connected ? $"connected to {details.Network}" : "not connected")}");
            if (port.Addresses.Count > 0)
                ConsoleBuffer.WriteBufferLine($"  Address:  {string.Join(", ", port.Addresses)}");
            if (details.Gateway.Length > 0)
                ConsoleBuffer.WriteBufferLine($"  Gateway:  {details.Gateway}");
            if (details.DnsServers.Count > 0)
                ConsoleBuffer.WriteBufferLine($"  DNS:      {string.Join(", ", details.DnsServers)}");
            ConsoleBuffer.WriteBufferLine($"  Setting:  {(details.Settings is not { } settings ? details.Locked
                : (settings.Automatic ? "automatic" : $"fixed, {settings.Address}")
                    + (settings.Automatic && settings.DnsServers.Count > 0 ? $", DNS from {string.Join(", ", settings.DnsServers)}" : ""))}");
            ConsoleBuffer.WriteBufferLine();
        }
        if (await new NetworkUndo(runner).GetAsync() is { } undo)
            ConsoleBuffer.WriteBufferLine($"{undo.What} in {undo.Left:m\\:ss}, unless you run: network keep");
    }

    private static async Task<int> SetAsync(PortManager ports, string port, PortSettings settings)
    {
        if (!await ports.SetAsync(port, settings))
        {
            ConsoleBuffer.WriteBufferLine($"Saved. It applies when {port} is next connected.");
            return 0;
        }
        ConsoleBuffer.WriteBufferLine($"Changed. {port} goes back to its previous address in {NetworkUndo.ConfirmTime.TotalMinutes} minutes, in case you can't reach this machine any more.");
        ConsoleBuffer.WriteBufferLine("To keep the change, log in again if needed and run: network keep");
        return 0;
    }

    private static void DisplayNetworkHelp()
    {
        ConsoleBuffer.WriteBufferLine("Network Usage:");
        ConsoleBuffer.WriteBufferLine("network: Show each network port with its address");
        ConsoleBuffer.WriteBufferLine("network auto <port>: Let the network give out the address");
        ConsoleBuffer.WriteBufferLine("network fixed <port> <address> <gateway> <dns> [dns]...: Always use the same address, such as:");
        ConsoleBuffer.WriteBufferLine("    network fixed eth0 192.168.1.20/24 192.168.1.1 1.1.1.1");
        ConsoleBuffer.WriteBufferLine("network dns <port> <server> [server]...|auto: Choose the DNS servers");
        ConsoleBuffer.WriteBufferLine("network keep: Keep the change you just made. Otherwise it undoes itself after 2 minutes");
        ConsoleBuffer.WriteBufferLine("-h, --help: Display this help message");
        ConsoleBuffer.WriteBufferLine("On Wi-Fi, a fixed address only counts for the network that it is connected to now.");
    }
}
