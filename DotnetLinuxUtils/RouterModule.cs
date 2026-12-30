using DotnetBash;

public static class RouterModule
{
    public static async Task<int> ProcessModuleCommandAsync(string[] args)
    {
        var router = new RouterManager(new BashExecutor());
        switch (args)
        {
            case []:
                return await ShowStatusAsync(router);

            case ["setup", .. var options]:
                return await SetUpAsync(router, options);

            case ["on"]:
                ConsoleBuffer.WriteBufferLine("Turning the router on...");
                await router.TurnOnAsync();
                if (await new NetworkUndo(new BashExecutor()).GetAsync() is not null)
                {
                    ConsoleBuffer.WriteBufferLine($"The access point is on. It turns itself off in {NetworkUndo.ConfirmTime.TotalMinutes} minutes, in case you can't reach this machine any more.");
                    ConsoleBuffer.WriteBufferLine("To leave it on, log in again if needed and run: network keep");
                    ConsoleBuffer.WriteBufferLine();
                }
                return await ShowStatusAsync(router);

            case ["off"]:
                await router.TurnOffAsync();
                ConsoleBuffer.WriteBufferLine("The router is off, and stays off after a restart.");
                return 0;

            case ["dhcp"]:
                return ShowLan();
            case ["dhcp", "reset"]:
                return await SetLanAsync(router, RouterLan.Default);
            case ["dhcp", "range", "auto"]:
                return await SetLanAsync(router, RouterManager.ReadLan() with { FirstAddress = null, LastAddress = null });
            case ["dhcp", "range", var first, var last]:
                return await SetLanAsync(router, RouterManager.ReadLan() with { FirstAddress = first, LastAddress = last });
            case ["dhcp", "lease", var minutes] when int.TryParse(minutes, out int lease):
                return await SetLanAsync(router, RouterManager.ReadLan() with { LeaseMinutes = lease });

            case ["dns", "auto"]:
                return await SetLanAsync(router, RouterManager.ReadLan() with { DnsServers = [] });
            case ["dns", _, ..]:
                return await SetLanAsync(router, RouterManager.ReadLan() with { DnsServers = args[1..] });
            case ["domain", var domain]:
                return await SetLanAsync(router, RouterManager.ReadLan() with { Domain = domain == "none" ? "" : domain });

            case ["reserve", var device, var address, .. var name] when name.Length <= 1:
                return await ReserveAsync(router, device, address, name.FirstOrDefault());
            case ["unreserve", var reserved]:
                var lan = RouterManager.ReadLan();
                var kept = lan.Reservations
                    .Where(r => !new[] { r.Address, r.HardwareAddress, r.Name }.Contains(reserved, StringComparer.OrdinalIgnoreCase)).ToList();
                if (kept.Count == lan.Reservations.Count)
                {
                    ConsoleBuffer.WriteBufferLine($"Nothing is reserved for {reserved}.");
                    return 1;
                }
                return await SetLanAsync(router, lan with { Reservations = kept });

            case ["cert"]:
                if (!File.Exists(RouterManager.CertificatePath))
                {
                    ConsoleBuffer.WriteBufferLine("There is no certificate yet. It is made when you set up a Wi-Fi network: router setup");
                    return 1;
                }
                ConsoleBuffer.WriteBufferLine($"The certificate is {RouterManager.CertificatePath}");
                ConsoleBuffer.WriteBufferLine("Install it on each device as a trusted Wi-Fi certificate, and give this as the domain:");
                ConsoleBuffer.WriteBufferLine($"  {Environment.MachineName}");
                ConsoleBuffer.WriteBufferLine("That way a device never sends a password to somebody else's network with the same name.");
                return 0;

            default:
                DisplayRouterHelp();
                return args is ["--help"] ? 0 : 1;
        }
    }

    private static async Task<int> ShowStatusAsync(RouterManager router)
    {
        var status = await router.GetStatusAsync();
        if (status.Settings is not { } settings)
        {
            ConsoleBuffer.WriteBufferLine("The router isn't set up yet. Start with: router setup");
            return 1;
        }

        Console.Write(settings.AccessPoint ? "Access point: " : "Router: ");
        ConsoleBuffer.WriteBufferColored(status.On ? "on" : "off", status.On ? ConsoleColor.Green : ConsoleColor.DarkGray);
        Console.WriteLine();
        ConsoleBuffer.WriteBufferLine($"Internet from:  {settings.From}");
        ConsoleBuffer.WriteBufferLine("Shared through: " + (settings.WifiName is null
            ? settings.To
            : $"{settings.To}, Wi-Fi network \"{settings.WifiName}\" ({(settings.FiveGigahertz ? "5" : "2.4")} GHz{(settings.Hidden ? ", hidden" : "")})"));
        ConsoleBuffer.WriteBufferLine($"Address:        {(settings.AccessPoint ? "given out by your network's router" : settings.Address)}");
        if (!status.On)
            return 0;

        if (status.Problem is not null)
        {
            Console.WriteLine();
            ConsoleBuffer.WriteBufferColored($"PROBLEM  {status.Problem}{Environment.NewLine}", ConsoleColor.Red);
        }

        Console.WriteLine();
        if (status.Clients.Count == 0)
        {
            ConsoleBuffer.WriteBufferLine("No devices are connected.");
        }
        else
        {
            int width = Math.Max("DEVICE".Length, status.Clients.Max(c => c.Name.Length));
            ConsoleBuffer.WriteBufferLine($"{"DEVICE".PadRight(width)}  {"ADDRESS",-15}  {"HARDWARE",-17}  {(settings.WifiName is null ? "" : "USER")}".TrimEnd());
            foreach (var client in status.Clients)
                ConsoleBuffer.WriteBufferLine(
                    $"{client.Name.PadRight(width)}  {client.Address,-15}  {client.HardwareAddress,-17}  {client.User}".TrimEnd());
        }
        return status.Problem is null ? 0 : 1;
    }

    private static int ShowLan()
    {
        var lan = RouterManager.ReadLan();
        ConsoleBuffer.WriteBufferLine($"Addresses:    {(lan.FirstAddress is null ? "chosen automatically" : $"{lan.FirstAddress} to {lan.LastAddress}")}");
        ConsoleBuffer.WriteBufferLine($"Kept for:     {lan.LeaseMinutes} minutes");
        ConsoleBuffer.WriteBufferLine($"DNS servers:  {(lan.DnsServers.Count == 0 ? "the same as this machine" : string.Join(", ", lan.DnsServers))}");
        ConsoleBuffer.WriteBufferLine($"Local names:  {(lan.Domain.Length == 0 ? "none" : $"<device>.{lan.Domain}")}");
        ConsoleBuffer.WriteBufferLine();
        if (lan.Reservations.Count == 0)
            ConsoleBuffer.WriteBufferLine("No addresses are reserved.");
        else
            ConsoleBuffer.WriteBufferLine($"{"RESERVED",-15}  {"HARDWARE",-17}  NAME");
        foreach (var reservation in lan.Reservations)
            ConsoleBuffer.WriteBufferLine($"{reservation.Address,-15}  {reservation.HardwareAddress,-17}  {reservation.Name}".TrimEnd());
        return 0;
    }

    private static async Task<int> SetLanAsync(RouterManager router, RouterLan lan)
    {
        await router.SetLanAsync(lan);
        ConsoleBuffer.WriteBufferLine("Saved.");
        ConsoleBuffer.WriteBufferLine();
        return ShowLan();
    }

    /// <param name="device">Its name, address or hardware address.</param>
    private static async Task<int> ReserveAsync(RouterManager router, string device, string address, string? name)
    {
        string hardware = device;
        if (!device.Contains(':'))
        {
            var clients = (await router.GetStatusAsync()).Clients
                .Where(c => c.Address == device || c.Name.Equals(device, StringComparison.OrdinalIgnoreCase)).ToList();
            if (clients.Count != 1)
            {
                ConsoleBuffer.WriteBufferLine(clients.Count == 0
                    ? $"No connected device is called {device}. Give its hardware address instead, or see the list with: router"
                    : $"Several devices are called {device}. Give the hardware address instead.");
                return 1;
            }
            hardware = clients[0].HardwareAddress;
            // Keeps the name that the device already goes by.
            name ??= clients[0].Name is "(no name)" ? "" : clients[0].Name;
        }
        return await SetLanAsync(router, RouterManager.ReadLan().Normalize()
            .Reserve(new RouterReservation(hardware.ToLowerInvariant(), address, name ?? "")));
    }

    private static async Task<int> SetUpAsync(RouterManager router, string[] options)
    {
        var given = new Dictionary<string, string>();
        for (int i = 0; i < options.Length; i += 2)
        {
            if (options[i] is not ("--from" or "--to" or "--address" or "--name" or "--band" or "--mode" or "--hidden") || i + 1 == options.Length)
            {
                DisplayRouterHelp();
                return 1;
            }
            given[options[i]] = options[i + 1];
        }

        var ports = await router.GetPortsAsync();
        if (ports.Count < 2)
        {
            ConsoleBuffer.WriteBufferLine("Sharing needs two network ports, such as Ethernet and Wi-Fi. This machine has "
                + (ports.Count == 0 ? "none." : $"only {ports[0].Name}."));
            return 1;
        }

        string Describe(string name) => ports.FirstOrDefault(p => p.Name == name) is { } port
            ? $"{name} ({(port.IsWifi ? "Wi-Fi" : "Ethernet")})" : name;

        string mode = "router";
        if (ports.Any(p => p.IsWifi) && ports.Any(p => !p.IsWifi))
        {
            ConsoleBuffer.WriteBufferLine("router: makes its own network, and gives out the addresses on it");
            ConsoleBuffer.WriteBufferLine("ap:     an access point, which adds Wi-Fi to the network you already have");
            mode = Ask("--mode", "What should this machine be, router or ap", mode);
        }
        else if (given.TryGetValue("--mode", out string? wanted))
        {
            mode = wanted;
        }
        if (mode is not ("router" or "ap"))
            throw new ArgumentException("The mode has to be router or ap.");
        bool accessPoint = mode == "ap";

        string from = Ask("--from", accessPoint ? "Cable to your network" : "Internet comes from",
            ((accessPoint ? null : ports.FirstOrDefault(p => p.HasInternet)) ?? ports.FirstOrDefault(p => !p.IsWifi) ?? ports[0]).Name, Describe);
        string to = Ask("--to", "Share it through",
            (ports.FirstOrDefault(p => p.Name != from && p.IsWifi) ?? ports.First(p => p.Name != from)).Name, Describe);
        string? wifiName = null;
        bool hidden = false;
        bool fiveGigahertz = false;
        if (ports.Any(p => p.Name == to && p.IsWifi))
        {
            wifiName = Ask("--name", "Name for the new Wi-Fi network", Environment.MachineName);
            string band = Ask("--band", "Band, 5 (faster) or 2.4 (reaches further)", "5");
            if (band is not ("5" or "2.4"))
                throw new ArgumentException("The band has to be 5 or 2.4.");
            fiveGigahertz = band == "5";
            string hide = Ask("--hidden", "Hide its name, yes or no", "no");
            if (hide is not ("yes" or "no"))
                throw new ArgumentException("Hidden has to be yes or no.");
            hidden = hide == "yes";
        }
        string address = accessPoint ? "" : Ask("--address", "This machine's address on the shared side",
            RouterManager.SuggestAddress(ports.Where(p => p.Name != to).ToList()));

        ConsoleBuffer.WriteBufferLine("Setting up...");
        await router.SetUpAsync(new RouterSettings(from, to, address, wifiName, fiveGigahertz, accessPoint, hidden));
        ConsoleBuffer.WriteBufferLine("Saved. Nothing is shared yet.");
        if (wifiName is not null)
        {
            ConsoleBuffer.WriteBufferLine("Add each person who may use it:  radius-users -a <name> <password>");
            ConsoleBuffer.WriteBufferLine("Set up their devices with:       router cert");
        }
        else
        {
            ConsoleBuffer.WriteBufferLine($"Plug the device or access point into {to}, not a network that already has a router.");
        }
        ConsoleBuffer.WriteBufferLine("Turn it on with:                 router on");
        return 0;

        // Uses the switch if it was given. Otherwise asks, or takes the suggestion if nobody is there to ask.
        string Ask(string option, string question, string suggestion, Func<string, string>? describe = null)
        {
            if (given.TryGetValue(option, out string? value))
                return value;
            if (Console.IsInputRedirected)
                return suggestion;
            Console.Write($"{question} [{describe?.Invoke(suggestion) ?? suggestion}]: ");
            string typed = Console.ReadLine()?.Trim() ?? "";
            return typed.Length == 0 ? suggestion : typed;
        }
    }

    private static void DisplayRouterHelp()
    {
        ConsoleBuffer.WriteBufferLine("Router Usage:");
        ConsoleBuffer.WriteBufferLine("router: Show whether it is on, and who is connected");
        ConsoleBuffer.WriteBufferLine("router setup: Choose what to share and how. Asks for anything not given with:");
        ConsoleBuffer.WriteBufferLine("    --mode <router|ap>  router makes its own network, ap adds Wi-Fi to the one you have");
        ConsoleBuffer.WriteBufferLine("    --from <port>       Where the internet comes from, such as eth0");
        ConsoleBuffer.WriteBufferLine("    --to <port>         Where to share it, such as wlan0");
        ConsoleBuffer.WriteBufferLine("    --name <name>       The name of the new Wi-Fi network, if sharing through Wi-Fi");
        ConsoleBuffer.WriteBufferLine("    --hidden <yes|no>   Whether to hide its name from lists of networks");
        ConsoleBuffer.WriteBufferLine("    --band <5|2.4>      Its band");
        ConsoleBuffer.WriteBufferLine("    --address <address> This machine's address there, such as 192.168.50.1/24");
        ConsoleBuffer.WriteBufferLine("router on: Start sharing, now and after every restart");
        ConsoleBuffer.WriteBufferLine("router off: Stop sharing");
        ConsoleBuffer.WriteBufferLine("router dhcp: Show the addresses and DNS settings that devices get. Change them with:");
        ConsoleBuffer.WriteBufferLine("    router reserve <device> <address> [name]   Always give a device the same address");
        ConsoleBuffer.WriteBufferLine("    router unreserve <device>                  Stop doing so");
        ConsoleBuffer.WriteBufferLine("    router dns <server> [server]...|auto       Choose the DNS servers");
        ConsoleBuffer.WriteBufferLine("    router domain <name>|none                  Name devices such as printer.lan");
        ConsoleBuffer.WriteBufferLine("    router dhcp range <first> <last>|auto      Choose which addresses to give out");
        ConsoleBuffer.WriteBufferLine("    router dhcp lease <minutes>                Choose how long devices keep one");
        ConsoleBuffer.WriteBufferLine("    router dhcp reset                          Go back to the defaults");
        ConsoleBuffer.WriteBufferLine("router cert: Show how to set up people's devices for the Wi-Fi network");
        ConsoleBuffer.WriteBufferLine("-h, --help: Display this help message");
        ConsoleBuffer.WriteBufferLine("On Wi-Fi, people sign in with a name and password from radius-users.");
    }
}
