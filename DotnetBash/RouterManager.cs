using System.Net;
using System.Net.NetworkInformation;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DotnetBash;

/// <param name="From">The network port with internet access, such as "eth0".</param>
/// <param name="To">The network port to share it through, such as "wlan0".</param>
/// <param name="Address">This machine's address on the shared side, such as "192.168.50.1/24". Empty for an access point.</param>
/// <param name="WifiName">The name of the Wi-Fi network to create, or null to share through a cable.</param>
/// <param name="FiveGigahertz">Whether that network uses 5 GHz instead of 2.4 GHz.</param>
/// <param name="AccessPoint">
/// Whether it adds Wi-Fi to the network that is already on <paramref name="From"/>, instead of making its own network.
/// </param>
/// <param name="Hidden">Whether devices don't show the Wi-Fi network in their lists. This doesn't make it safer.</param>
public sealed record RouterSettings(
    string From, string To, string Address, string? WifiName, bool FiveGigahertz, bool AccessPoint = false,
    bool Hidden = false);

/// <param name="HasInternet">Whether it has a way out, so it is plugged into or signed in to a network with a router.</param>
public sealed record NetworkPort(string Name, bool IsWifi, bool Connected, bool HasInternet, IReadOnlyList<string> Addresses);

/// <param name="User">Who signed in, or null if unknown or connected by cable.</param>
public sealed record RouterClient(string Address, string Name, string HardwareAddress, string? User);

/// <param name="Problem">What stops it from working while it is on, or null.</param>
public sealed record RouterStatus(RouterSettings? Settings, bool On, string? Problem, IReadOnlyList<RouterClient> Clients);

/// <summary>
/// Shares this machine's internet connection, through a cable or as a Wi-Fi network where each person signs in
/// with their own name and password from FreeRADIUS. Can also be an access point, which adds such a Wi-Fi network to an
/// existing network and leaves the addresses to that network's router.
/// </summary>
/// <remarks>
/// NetworkManager's sharing mode does the routing and gives out addresses. NetworkManager can't check passwords with
/// FreeRADIUS, so for Wi-Fi, hostapd runs the radio and joins it to a bridge that NetworkManager shares.
/// </remarks>
public sealed partial class RouterManager(ICommandRunner runner)
{
    public const string CertificatePath = Folder + "/ca.crt";

    private const string Folder = "/etc/dotnet-linux-utils/router";
    private const string SettingsPath = Folder + "/settings.json";
    private const string LanPath = Folder + "/lan.json";
    // Read by the DHCP and DNS server that NetworkManager runs while it shares.
    private const string DnsmasqPath = "/etc/NetworkManager/dnsmasq-shared.d/zz-dotnet-linux-utils-router.conf";
    private const string Profile = "router";
    private const string Bridge = "router0";
    private const string WifiService = "router-wifi.service";
    private const string UnmanagedPath = "/etc/NetworkManager/conf.d/zz-dotnet-linux-utils-router.conf";

    // For an access point. Its files are in /run until somebody confirms that this machine can still be reached, so that
    // a restart undoes everything.
    private const string PortProfile = "router-port";
    private const string AccessPointUndo = "The access point is turned off again";
    private const string TemporaryProfiles = "/run/NetworkManager/system-connections";
    private const string StoredProfiles = "/etc/NetworkManager/system-connections";
    private const string TemporaryUnmanagedPath = "/run/NetworkManager/conf.d/zz-dotnet-linux-utils-router.conf";

    private const string Radius = "/etc/freeradius/3.0";
    private const string RadiusModulePath = Radius + "/mods-enabled/router_eap";
    private const string RadiusSitePath = Radius + "/sites-enabled/router";

    // hostapd's own address as a FreeRADIUS client. Separate from 127.0.0.1, which FreeRADIUS already has settings for.
    private const string RadiusClientAddress = "127.0.0.2";

    private static readonly TimeSpan RenewBefore = TimeSpan.FromDays(60);

    private readonly NetworkUndo _undo = new(runner);

    public static RouterSettings? ReadSettings() =>
        File.Exists(SettingsPath) ? JsonSerializer.Deserialize<RouterSettings>(File.ReadAllText(SettingsPath)) : null;

    /// <summary>Returns the DHCP and DNS settings, or the defaults if none were saved.</summary>
    public static RouterLan ReadLan() =>
        File.Exists(LanPath) && JsonSerializer.Deserialize<RouterLan>(File.ReadAllText(LanPath)) is { } lan ? lan : RouterLan.Default;

    /// <summary>
    /// Checks and saves the DHCP and DNS settings. If the router is on, they apply at once, which interrupts everyone
    /// for a few seconds.
    /// </summary>
    public async Task SetLanAsync(RouterLan lan, CancellationToken cancellationToken = default)
    {
        var settings = ReadSettings() ?? throw new InvalidOperationException("Set it up first: router setup");
        if (settings.AccessPoint)
            throw new InvalidOperationException("An access point leaves addresses and DNS to the network's own router.");
        lan = lan.Normalize();
        lan.Check(settings.Address, Environment.MachineName);

        var previous = ReadLan();
        await WriteLanAsync(lan, cancellationToken);
        if (!await IsOnAsync(cancellationToken))
            return;
        try
        {
            await ApplyLanAsync(settings, lan, cancellationToken);
        }
        catch (CommandFailedException)
        {
            // Back to what worked. The first failure is the one worth reporting.
            try
            {
                await WriteLanAsync(previous, cancellationToken);
                await ApplyLanAsync(settings, previous, cancellationToken);
            }
            catch (CommandFailedException) { }
            throw;
        }
    }

    private Task WriteLanAsync(RouterLan lan, CancellationToken cancellationToken) =>
        WriteFileAsync(LanPath, JsonSerializer.Serialize(lan) + "\n", "644", "root", cancellationToken);

    private async Task ApplyLanAsync(RouterSettings settings, RouterLan lan, CancellationToken cancellationToken)
    {
        await WriteDnsmasqAsync(settings, lan, cancellationToken);
        // Clears a range or time that was set before, then sets the new ones.
        string[] options = LanOptions(lan);
        if (options.Length > 0 || await HasLanOptionsAsync(cancellationToken))
            await RunAsync("Saving the network", "sudo", ["nmcli", "connection", "modify", "id", Profile,
                "ipv4.shared-dhcp-range", "", "ipv4.shared-dhcp-lease-time", "0", .. options], cancellationToken);
        await RunAsync("Starting to share", "sudo", ["nmcli", "connection", "up", "id", Profile], cancellationToken);
        // hostapd joins the radio to the bridge when it starts, which the step above can undo.
        if (settings.WifiName is not null)
            await RunAsync("Restarting the Wi-Fi network", "sudo", ["systemctl", "restart", WifiService], cancellationToken);
    }

    /// <summary>Whether the shared network has a range or time of its own. False on versions that don't know them.</summary>
    private async Task<bool> HasLanOptionsAsync(CancellationToken cancellationToken)
    {
        var result = await runner.RunAsync("nmcli",
            ["-g", "ipv4.shared-dhcp-range,ipv4.shared-dhcp-lease-time", "connection", "show", "id", Profile],
            cancellationToken: cancellationToken);
        return result.Success && result.StandardOutput.Split('\n').Any(v => v.Trim() is not ("" or "0" or "0 (default)"));
    }

    /// <summary>
    /// Returns NetworkManager's options for these settings. Only names what differs from its defaults, because versions
    /// before 1.52 don't know these options.
    /// </summary>
    private static string[] LanOptions(RouterLan lan) =>
    [
        .. lan.FirstAddress is null ? Array.Empty<string>() : ["ipv4.shared-dhcp-range", $"{lan.FirstAddress},{lan.LastAddress}"],
        .. lan.LeaseMinutes == RouterLan.Default.LeaseMinutes ? Array.Empty<string>() : ["ipv4.shared-dhcp-lease-time", $"{lan.LeaseMinutes * 60}"]
    ];

    private async Task WriteDnsmasqAsync(RouterSettings settings, RouterLan lan, CancellationToken cancellationToken)
    {
        string content = lan.FormatDnsmasq(settings.Address, Environment.MachineName);
        // Tested first, because the network doesn't come up if dnsmasq refuses its settings.
        var test = await runner.RunAsync("sudo", ["dnsmasq", "--test", "--conf-file=-"],
            cancellationToken: cancellationToken, standardInput: content);
        test.EnsureSuccess("Checking the DHCP and DNS settings");
        await WriteFileAsync(DnsmasqPath, content, "644", "root", cancellationToken);
    }

    /// <summary>Returns the machine's wired and Wi-Fi ports.</summary>
    public async Task<IReadOnlyList<NetworkPort>> GetPortsAsync(CancellationToken cancellationToken = default)
    {
        var list = await RunAsync("Listing the network ports", "nmcli",
            ["-t", "-f", "DEVICE,TYPE,STATE", "device"], cancellationToken);

        var ports = new List<NetworkPort>();
        foreach (string[] fields in list.StandardOutput.Split('\n').Select(l => l.Split(':')).Where(f => f.Length >= 3))
        {
            if (fields[1] is not ("ethernet" or "wifi"))
                continue;
            var details = await RunAsync($"Reading {fields[0]}", "nmcli",
                ["-t", "-f", "IP4.ADDRESS,IP4.GATEWAY", "device", "show", fields[0]], cancellationToken);
            string[] lines = details.StandardOutput.Split('\n');
            ports.Add(new NetworkPort(fields[0], fields[1] == "wifi", fields[2].StartsWith("connected"),
                lines.Any(l => l.StartsWith("IP4.GATEWAY:") && IPAddress.TryParse(l["IP4.GATEWAY:".Length..], out _)),
                lines.Where(l => l.StartsWith("IP4.ADDRESS")).Select(l => l[(l.IndexOf(':') + 1)..]).ToList()));
        }
        return ports;
    }

    /// <summary>Suggests an address range that none of the ports uses.</summary>
    public static string SuggestAddress(IReadOnlyList<NetworkPort> ports) =>
        Enumerable.Range(50, 200).Select(n => $"192.168.{n}.1/24")
            .First(address => ports.SelectMany(p => p.Addresses).All(used => !Overlap(address, used)));

    /// <summary>Checks and saves the settings, and prepares everything that turning it on needs.</summary>
    public async Task SetUpAsync(RouterSettings settings, CancellationToken cancellationToken = default)
    {
        if (await IsOnAsync(cancellationToken))
            throw new InvalidOperationException("The router is on. Turn it off before changing its settings: router off");

        var ports = await GetPortsAsync(cancellationToken);
        CheckSettings(settings, ports);
        if (!settings.AccessPoint)
            CheckLan(settings);
        string country = "";
        if (settings.WifiName is not null)
        {
            CheckPrograms();
            country = await CheckRadioAsync(cancellationToken);
        }

        await RunAsync("Preparing the settings", "sudo", ["install", "-d", "-m", "755", Folder], cancellationToken);
        if (settings.WifiName is not null)
            await SetUpWifiAsync(settings, country, cancellationToken);

        await WriteFileAsync(SettingsPath, JsonSerializer.Serialize(settings) + "\n", "644", "root", cancellationToken);
    }

    /// <summary>Starts sharing, now and after every restart.</summary>
    /// <param name="connectedThrough">
    /// This machine's address that the person asking is connected to, so that they aren't cut off. Defaults to the SSH
    /// session's.
    /// </param>
    public async Task TurnOnAsync(string? connectedThrough = null, CancellationToken cancellationToken = default)
    {
        var settings = ReadSettings() ?? throw new InvalidOperationException("Set it up first: router setup");
        if (await IsOnAsync(cancellationToken))
            throw new InvalidOperationException("The router is already on.");

        var ports = await GetPortsAsync(cancellationToken);
        CheckSettings(settings, ports);
        await _undo.ThrowIfWaitingAsync(cancellationToken);
        var from = ports.First(p => p.Name == settings.From);
        var to = ports.First(p => p.Name == settings.To);
        if (!from.HasInternet)
            throw new InvalidOperationException($"{from.Name} has no internet connection to share. Connect it first.");
        // Answering address requests on a network that already has a router would disrupt everyone on it.
        if (!to.IsWifi && (to.HasInternet || await FindsRouterAsync(to, cancellationToken)))
            throw new InvalidOperationException(
                $"{to.Name} is plugged into a network that already has a router. Move its cable to the device you want to share with first.");
        if (Owns(to, connectedThrough ?? SshAddress()))
            throw new InvalidOperationException(
                $"You are connected through {to.Name}, and would lose this connection. Connect through {from.Name} first.");
        if (settings.AccessPoint)
        {
            await TurnOnAccessPointAsync(settings, from, cancellationToken);
            return;
        }
        CheckLan(settings);
        var lan = ReadLan();

        try
        {
            if (settings.WifiName is not null)
            {
                await RenewCertificateAsync(cancellationToken);
                await TakeOverRadioAsync(settings, UnmanagedPath, cancellationToken);
            }

            await WriteDnsmasqAsync(settings, lan, cancellationToken);
            string[] kind = settings.WifiName is null
                ? ["type", "ethernet", "ifname", settings.To]
                : ["type", "bridge", "ifname", Bridge, "bridge.stp", "no"];
            await RunAsync("Saving the network", "sudo",
                ["nmcli", "connection", "add", "con-name", Profile, .. kind,
                    "connection.autoconnect", "yes", "connection.autoconnect-priority", "100",
                    "ipv4.method", "shared", "ipv4.addresses", settings.Address, "ipv6.method", "disabled",
                    .. LanOptions(lan)],
                cancellationToken);
            await RunAsync("Starting to share", "sudo", ["nmcli", "connection", "up", "id", Profile], cancellationToken);

            if (settings.WifiName is not null)
            {
                await RunAsync("Starting the Wi-Fi network", "sudo",
                    ["systemctl", "enable", "--now", WifiService], cancellationToken);
                // If the radio refuses the settings, that shows within a moment of starting.
                await Task.Delay(TimeSpan.FromSeconds(3), cancellationToken);
            }
        }
        catch (CommandFailedException)
        {
            // The first failure is the one worth reporting.
            try { await TurnOffAsync(cancellationToken); }
            catch (CommandFailedException) { }
            throw;
        }
    }

    /// <summary>
    /// Joins the cable port and the new Wi-Fi network, so that this machine's own address moves to the bridge between
    /// them. That can cut off this machine, so it undoes itself unless it is kept. See <see cref="NetworkUndo"/>.
    /// </summary>
    private async Task TurnOnAccessPointAsync(RouterSettings settings, NetworkPort from, CancellationToken cancellationToken)
    {
        string hardware = (await RunAsync($"Reading {from.Name}", "nmcli",
            ["-e", "no", "-g", "GENERAL.HWADDR", "device", "show", from.Name], cancellationToken)).StandardOutput.Trim();
        // The bridge keeps the port's hardware address and settings, so that this machine's address stays the same.
        string[] address = await new PortManager(runner).GetOptionsAsync(from, cancellationToken);
        string bridge = $"{TemporaryProfiles}/{Profile}.nmconnection", port = $"{TemporaryProfiles}/{PortProfile}.nmconnection";

        await RenewCertificateAsync(cancellationToken);
        await _undo.ScheduleAsync(AccessPointUndo, AccessPointOff(settings),
            keep:
            [
                ["install", "-m", "600", bridge, $"{StoredProfiles}/{Profile}.nmconnection"],
                ["install", "-m", "600", port, $"{StoredProfiles}/{PortProfile}.nmconnection"],
                ["install", "-D", "-m", "644", TemporaryUnmanagedPath, UnmanagedPath],
                ["systemctl", "enable", WifiService]
            ], cancellationToken);
        try
        {
            await TakeOverRadioAsync(settings, TemporaryUnmanagedPath, cancellationToken);
            await RunAsync("Saving the network", "sudo", ["install", "-d", "-m", "755", TemporaryProfiles], cancellationToken);
            await WriteFileAsync(bridge, BridgeProfile(hardware, address), "600", "root", cancellationToken);
            await WriteFileAsync(port, BridgePortProfile(from.Name), "600", "root", cancellationToken);
            await RunAsync("Saving the network", "sudo", ["nmcli", "connection", "load", bridge, port], cancellationToken);
            await RunAsync($"Joining {from.Name} to the access point", "sudo",
                ["nmcli", "--wait", "45", "connection", "up", "id", PortProfile], cancellationToken);
            for (int seconds = 0; !await HasInternetAsync(Bridge, cancellationToken); seconds++)
            {
                if (seconds == 45)
                    throw new InvalidOperationException("The access point got no address from your network.");
                await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken);
            }
            await RunAsync("Starting the Wi-Fi network", "sudo", ["systemctl", "start", WifiService], cancellationToken);
            await Task.Delay(TimeSpan.FromSeconds(3), cancellationToken);
        }
        catch
        {
            await _undo.UndoNowAsync(CancellationToken.None);
            throw;
        }
    }

    /// <summary>The commands that turn an access point off. The last one gives the cable port its connection back.</summary>
    private static string[][] AccessPointOff(RouterSettings settings) =>
    [
        ["systemctl", "disable", "--now", WifiService],
        ["nmcli", "connection", "delete", "id", PortProfile],
        ["nmcli", "connection", "delete", "id", Profile],
        ["rm", "-f", "--", $"{TemporaryProfiles}/{Profile}.nmconnection", $"{TemporaryProfiles}/{PortProfile}.nmconnection",
            $"{StoredProfiles}/{Profile}.nmconnection", $"{StoredProfiles}/{PortProfile}.nmconnection",
            TemporaryUnmanagedPath, UnmanagedPath],
        ["nmcli", "general", "reload"],
        ["nmcli", "device", "set", settings.To, "managed", "yes"],
        ["nmcli", "--wait", "45", "device", "connect", settings.From]
    ];

    private static string BridgeProfile(string hardwareAddress, string[] options)
    {
        // Pairs of a name and a value, such as "ipv4.method" and "auto".
        var given = options.Chunk(2).Where(o => o[0].StartsWith("ipv4.") && o[1].Length > 0).ToDictionary(o => o[0]["ipv4.".Length..], o => o[1]);
        string ipv4 = given.GetValueOrDefault("method") == "manual"
            ? $"method=manual\naddress1={given["addresses"].Split(',')[0].Trim()}{(given.TryGetValue("gateway", out string? gateway) ? $",{gateway}" : "")}\n"
            : "method=auto\n";
        if (given.TryGetValue("dns", out string? dns))
            ipv4 += $"dns={dns.Replace(',', ';')};\nignore-auto-dns=true\n";
        return $"""
            [connection]
            id={Profile}
            uuid=5b0f7a3e-3c1d-4f0e-9d57-6a1d1c0e7a01
            type=bridge
            interface-name={Bridge}
            autoconnect-priority=100

            [bridge]
            mac-address={hardwareAddress}
            stp=false

            [ipv4]
            {ipv4}
            [ipv6]
            method=auto

            """;
    }

    private static string BridgePortProfile(string port) => $"""
        [connection]
        id={PortProfile}
        uuid=5b0f7a3e-3c1d-4f0e-9d57-6a1d1c0e7a02
        type=ethernet
        interface-name={port}
        autoconnect-priority=100
        master={Bridge}
        slave-type=bridge

        """;

    /// <summary>Takes the Wi-Fi away from NetworkManager, so that hostapd can use it.</summary>
    private async Task TakeOverRadioAsync(RouterSettings settings, string path, CancellationToken cancellationToken)
    {
        await RunAsync("Preparing the settings", "sudo",
            ["install", "-d", "-m", "755", path[..path.LastIndexOf('/')]], cancellationToken);
        await WriteFileAsync(path, $"[keyfile]\nunmanaged-devices=interface-name:{settings.To}\n", "644", "root", cancellationToken);
        await RunAsync("Turning on Wi-Fi", "sudo", ["nmcli", "radio", "wifi", "on"], cancellationToken);
        await RunAsync("Reloading the network settings", "sudo", ["nmcli", "general", "reload"], cancellationToken);
        await RunAsync($"Taking over {settings.To}", "sudo", ["nmcli", "device", "set", settings.To, "managed", "no"], cancellationToken);
    }

    /// <summary>Stops sharing and gives the port back to its normal use. Does no harm if it is already off.</summary>
    public async Task TurnOffAsync(CancellationToken cancellationToken = default)
    {
        if (ReadSettings() is not { } settings)
            return;
        if (settings.AccessPoint)
        {
            if (await _undo.GetAsync(cancellationToken) is { What: AccessPointUndo })
            {
                await _undo.UndoNowAsync(cancellationToken);
                return;
            }
            var off = await runner.RunAsync("sudo", ["bash", "-c", NetworkUndo.Script(AccessPointOff(settings))],
                cancellationToken: cancellationToken);
            off.EnsureSuccess($"Giving back {settings.From}");
            return;
        }

        // Does every step even if one fails, so that the port is given back as far as possible.
        CommandFailedException? failure = null;
        async Task TryAsync(string action, params string[] command)
        {
            var result = await runner.RunAsync("sudo", command, cancellationToken: cancellationToken);
            if (!result.Success)
                failure ??= new CommandFailedException(action, result);
        }

        if (settings.WifiName is not null)
            await TryAsync("Stopping the Wi-Fi network", "systemctl", "disable", "--now", WifiService);

        // Deleted instead of only stopped: NetworkManager doesn't set up a port by itself while any profile for it
        // exists, so after a restart the port would stay dead. Fails if there is no profile.
        await runner.RunAsync("sudo", ["nmcli", "connection", "delete", "id", Profile], cancellationToken: cancellationToken);

        await TryAsync("Removing the DHCP and DNS settings", "rm", "-f", "--", DnsmasqPath);

        if (settings.WifiName is not null)
        {
            await TryAsync("Giving back the Wi-Fi", "rm", "-f", "--", UnmanagedPath);
            await TryAsync("Reloading the network settings", "nmcli", "general", "reload");
            await TryAsync($"Giving back {settings.To}", "nmcli", "device", "set", settings.To, "managed", "yes");
        }
        else
        {
            // Back to normal use at once, without waiting for the result: there may be nothing plugged in.
            await runner.RunAsync("sudo", ["nmcli", "--wait", "0", "device", "connect", settings.To],
                cancellationToken: cancellationToken);
        }

        if (failure is not null)
            throw failure;
    }

    /// <summary>Uses a cable port as an ordinary device would, to see if a router answers.</summary>
    private async Task<bool> FindsRouterAsync(NetworkPort port, CancellationToken cancellationToken)
    {
        if (port.Connected)
            return false; // Its address was set by hand, and without a router.

        await runner.RunAsync("sudo", ["nmcli", "--wait", "15", "device", "connect", port.Name],
            cancellationToken: cancellationToken);
        var ports = await GetPortsAsync(cancellationToken);
        return ports.Any(p => p.Name == port.Name && p.HasInternet);
    }

    public async Task<RouterStatus> GetStatusAsync(CancellationToken cancellationToken = default)
    {
        var settings = ReadSettings();
        if (settings is null || !await IsOnAsync(cancellationToken))
            return new RouterStatus(settings, false, null, []);

        return new RouterStatus(settings, true, await FindProblemAsync(settings, cancellationToken),
            await GetClientsAsync(settings, cancellationToken));
    }

    /// <summary>For <see cref="HealthReader"/>. Returns null if the router is off.</summary>
    public async Task<HealthCheck?> CheckAsync(CancellationToken cancellationToken = default)
    {
        if (ReadSettings() is not { } settings || !await IsOnAsync(cancellationToken))
            return null;

        string value = settings.AccessPoint
            ? $"Access point {settings.WifiName}"
            : $"Sharing {settings.From} through {settings.WifiName ?? settings.To}";
        if (await FindProblemAsync(settings, cancellationToken) is string problem)
            return new HealthCheck(HealthLevel.Problem, "Router", problem, "See more with: router");
        if (settings.WifiName is not null && CertificateTimeLeft() < RenewBefore)
            return new HealthCheck(HealthLevel.Warning, "Router", $"{value}, but its certificate expires soon",
                "Renew it with: router off, then router on");
        return new HealthCheck(HealthLevel.Ok, "Router", value);
    }

    private static void CheckSettings(RouterSettings settings, IReadOnlyList<NetworkPort> ports)
    {
        foreach (string name in new[] { settings.From, settings.To })
            if (ports.All(p => p.Name != name))
                throw new ArgumentException(
                    $"There is no network port {name}. This machine has: {string.Join(", ", ports.Select(p => p.Name))}");
        if (settings.From == settings.To)
            throw new ArgumentException("The two network ports have to be different.");

        bool toWifi = ports.First(p => p.Name == settings.To).IsWifi;
        if (toWifi != settings.WifiName is not null)
            throw new ArgumentException(toWifi
                ? "Sharing through Wi-Fi needs a network name."
                : $"{settings.To} is a cable port, so it can't have a Wi-Fi network name.");
        if (settings.WifiName is not null && Encoding.UTF8.GetByteCount(settings.WifiName) is 0 or > 32)
            throw new ArgumentException("The Wi-Fi network name has to be 1 to 32 characters.");
        if (settings.AccessPoint)
        {
            if (!toWifi || ports.First(p => p.Name == settings.From).IsWifi)
                throw new ArgumentException("An access point needs a cable to your network, and Wi-Fi to share it through.");
            return;
        }

        if (!AddressFormat().IsMatch(settings.Address) || !IPNetwork.TryParse(NetworkOf(settings.Address), out var network)
            || network.PrefixLength is < 16 or > 28 || settings.Address.StartsWith($"{network.BaseAddress}/"))
            throw new ArgumentException($"\"{settings.Address}\" is not a usable address. Use one like 192.168.50.1/24.");
        var clash = ports.FirstOrDefault(p => p.Name != settings.To && p.Addresses.Any(a => Overlap(a, settings.Address)));
        if (clash is not null)
            throw new ArgumentException($"{settings.Address} overlaps with the network on {clash.Name}. Choose another range.");
    }

    private static void CheckLan(RouterSettings settings)
    {
        try
        {
            ReadLan().Check(settings.Address, Environment.MachineName);
        }
        catch (ArgumentException ex)
        {
            throw new ArgumentException($"The DHCP settings don't fit {settings.Address}: {ex.Message} Change them first, or run: router dhcp reset");
        }
    }

    private static void CheckPrograms()
    {
        var missing = new List<string>();
        if (!File.Exists("/usr/sbin/hostapd")) missing.Add("hostapd");
        if (!Directory.Exists(Radius)) missing.Add("freeradius");
        if (missing.Count > 0)
            throw new InvalidOperationException($"Creating a Wi-Fi network needs more software: sudo apt install {string.Join(' ', missing)}");
    }

    /// <summary>Returns the country whose radio rules apply.</summary>
    private async Task<string> CheckRadioAsync(CancellationToken cancellationToken)
    {
        // Full path: ordinary users don't have /usr/sbin on their PATH.
        var list = await RunAsync("Checking the Wi-Fi adapter", "/usr/sbin/iw", ["list"], cancellationToken);
        if (!AccessPointMode().IsMatch(list.StandardOutput))
            throw new InvalidOperationException("This Wi-Fi adapter can't create a network.");

        var rules = await RunAsync("Checking the Wi-Fi country", "/usr/sbin/iw", ["reg", "get"], cancellationToken);
        string country = Country().Match(rules.StandardOutput).Groups[1].Value;
        return country is "" or "00" or "99"
            ? throw new InvalidOperationException(
                "Set your Wi-Fi country first, because it decides which channels are legal: sudo raspi-config nonint do_wifi_country US")
            : country;
    }

    private async Task SetUpWifiAsync(RouterSettings settings, string country, CancellationToken cancellationToken)
    {
        string secret = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));

        // Keeps an existing authority, so that devices that already trust it don't have to be set up again.
        if (!File.Exists(CertificatePath))
        {
            var authority = RouterCertificates.CreateAuthority(settings.WifiName!);
            await WriteFileAsync($"{Folder}/ca.key", authority.PrivateKey, "600", "root", cancellationToken);
            await WriteFileAsync(CertificatePath, authority.Certificate, "644", "root", cancellationToken);
        }
        await WriteServerCertificateAsync(cancellationToken);

        await WriteFileAsync(RadiusModulePath, RadiusModule, "640", "freerad", cancellationToken);
        await WriteFileAsync(RadiusSitePath, RadiusSite(secret), "640", "freerad", cancellationToken);
        await WriteFileAsync($"{Folder}/hostapd.conf", AccessPoint(settings, country, secret), "600", "root", cancellationToken);

        // Test before restarting, because a mistake would stop FreeRADIUS for everything else that uses it.
        var test = await runner.RunAsync("sudo", ["freeradius", "-C", "-x", "-l", "stdout"], cancellationToken: cancellationToken);
        if (!test.Success)
        {
            await RemoveRadiusFilesAsync(cancellationToken);
            string reason = string.Join('\n', test.StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries).TakeLast(3));
            throw new InvalidOperationException($"FreeRADIUS rejected the settings, so they were removed again:\n{reason}");
        }
        try
        {
            await RestartRadiusAsync(cancellationToken);
        }
        catch (CommandFailedException)
        {
            await RemoveRadiusFilesAsync(cancellationToken);
            await RestartRadiusAsync(cancellationToken);
            throw new InvalidOperationException(
                "FreeRADIUS didn't start with the new settings, so they were removed again. See why with: services log freeradius");
        }
    }

    // Forgets the settings too, because an earlier Wi-Fi setup needs the same files.
    private async Task RemoveRadiusFilesAsync(CancellationToken cancellationToken) =>
        await RunAsync("Undoing the FreeRADIUS settings", "sudo",
            ["rm", "-f", "--", RadiusModulePath, RadiusSitePath, SettingsPath], cancellationToken);

    private async Task RenewCertificateAsync(CancellationToken cancellationToken)
    {
        if (CertificateTimeLeft() >= RenewBefore)
            return;
        await WriteServerCertificateAsync(cancellationToken);
        await RestartRadiusAsync(cancellationToken);
    }

    private async Task WriteServerCertificateAsync(CancellationToken cancellationToken)
    {
        var key = await RunAsync("Reading the certificate key", "sudo", ["cat", $"{Folder}/ca.key"], cancellationToken);
        var authority = new PemPair(File.ReadAllText(CertificatePath), key.StandardOutput);
        var server = RouterCertificates.CreateServer(authority, Environment.MachineName);
        await WriteFileAsync($"{Folder}/server.key", server.PrivateKey, "640", "freerad", cancellationToken);
        await WriteFileAsync($"{Folder}/server.crt", server.Certificate, "644", "root", cancellationToken);
    }

    private static TimeSpan CertificateTimeLeft() =>
        RouterCertificates.Expiry(File.ReadAllText($"{Folder}/server.crt")) - DateTimeOffset.UtcNow;

    private async Task RestartRadiusAsync(CancellationToken cancellationToken) =>
        await RunAsync("Restarting FreeRADIUS", "sudo", ["systemctl", "restart", "freeradius"], cancellationToken);

    private async Task<bool> IsOnAsync(CancellationToken cancellationToken)
    {
        var result = await RunAsync("Reading the network", "nmcli",
            ["-t", "-f", "NAME", "connection", "show", "--active"], cancellationToken);
        return result.StandardOutput.Split('\n').Contains(Profile);
    }

    private async Task<bool> HasInternetAsync(string device, CancellationToken cancellationToken)
    {
        var result = await runner.RunAsync("nmcli",
            ["-e", "no", "-g", "IP4.GATEWAY", "device", "show", device], cancellationToken: cancellationToken);
        return result.Success && IPAddress.TryParse(result.StandardOutput.Trim(), out _);
    }

    private async Task<string?> FindProblemAsync(RouterSettings settings, CancellationToken cancellationToken)
    {
        if (!await HasInternetAsync(settings.AccessPoint ? Bridge : settings.From, cancellationToken))
            return $"{settings.From} has lost its internet connection";
        if (settings.WifiName is null)
            return null;

        var services = await new ServiceManager(runner).GetStatusAsync(["router-wifi", "freeradius"], cancellationToken);
        if (!services[0].Running)
            return "The Wi-Fi network isn't running. See why with: services log router-wifi";
        return services[1].Running ? null : "FreeRADIUS isn't running, so nobody can sign in";
    }

    private async Task<IReadOnlyList<RouterClient>> GetClientsAsync(
        RouterSettings settings, CancellationToken cancellationToken)
    {
        string port = settings.WifiName is null ? settings.To : Bridge;
        // Missing until the first device connects.
        var leases = await runner.RunAsync("sudo",
            ["cat", $"/var/lib/NetworkManager/dnsmasq-{port}.leases"], cancellationToken: cancellationToken);
        string stations = settings.WifiName is null ? ""
            : (await runner.RunAsync("sudo", ["hostapd_cli", "-p", "/run/router-wifi", "-i", settings.To, "all_sta"],
                cancellationToken: cancellationToken)).StandardOutput;
        if (settings.AccessPoint)
        {
            // The network's own router gives out the addresses, so only those of devices that talked to this machine are known.
            var neighbors = await runner.RunAsync("ip", ["-4", "neigh", "show", "dev", Bridge], cancellationToken: cancellationToken);
            return ParseAccessPointClients(neighbors.StandardOutput, stations);
        }
        return ParseClients(leases.Success ? leases.StandardOutput : "", settings.WifiName is null ? null : stations);
    }

    /// <summary>Combines dnsmasq's leases with hostapd's list of who is connected.</summary>
    /// <param name="stations">Null when sharing by cable, where only the leases are known.</param>
    public static IReadOnlyList<RouterClient> ParseClients(string leases, string? stations)
    {
        var users = ParseStations(stations ?? "");

        // Each lease: expiry, hardware address, address, name or *, client id.
        return leases.Split('\n').Select(line => line.Split(' '))
            .Where(f => f.Length >= 4 && (stations is null || users.ContainsKey(f[1])))
            .Select(f => new RouterClient(f[2], f[3] == "*" ? "(no name)" : f[3], f[1], users.GetValueOrDefault(f[1])))
            .ToList();
    }

    internal static IReadOnlyList<RouterClient> ParseAccessPointClients(string neighbors, string stations)
    {
        // Each line: address, "lladdr", hardware address, state.
        var addresses = neighbors.Split('\n').Select(l => l.Split(' ')).Where(f => f.Length >= 3 && f[1] == "lladdr")
            .GroupBy(f => f[2], StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First()[0], StringComparer.OrdinalIgnoreCase);
        return ParseStations(stations)
            .Select(s => new RouterClient(addresses.GetValueOrDefault(s.Key, ""), "(no name)", s.Key, s.Value)).ToList();
    }

    /// <summary>Returns who uses each connected device, by its hardware address.</summary>
    private static Dictionary<string, string?> ParseStations(string stations)
    {
        var users = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        string current = "";
        foreach (string line in stations.Split('\n'))
        {
            if (HardwareAddress().IsMatch(line))
                users[current = line] = null;
            else if (line.StartsWith("dot1xAuthSessionUserName="))
                users[current] = line["dot1xAuthSessionUserName=".Length..];
        }
        return users;
    }

    private static string? SshAddress()
    {
        // Client address, client port, server address, server port.
        string[] connection = Environment.GetEnvironmentVariable("SSH_CONNECTION")?.Split(' ') ?? [];
        return connection.Length == 4 ? connection[2] : null;
    }

    /// <summary>Whether an address, IPv4 or IPv6, belongs to a port.</summary>
    private static bool Owns(NetworkPort port, string? address)
    {
        if (!IPAddress.TryParse(address, out var wanted))
            return false;
        if (wanted.IsIPv4MappedToIPv6)
            wanted = wanted.MapToIPv4();
        // Compared as bytes, because a local IPv6 address can also name the port it was used on.
        return NetworkInterface.GetAllNetworkInterfaces().Where(i => i.Name == port.Name)
            .SelectMany(i => i.GetIPProperties().UnicastAddresses)
            .Any(a => a.Address.GetAddressBytes().AsSpan().SequenceEqual(wanted.GetAddressBytes()));
    }

    private static string NetworkOf(string address)
    {
        string[] parts = address.Split('/');
        if (parts.Length != 2 || !IPAddress.TryParse(parts[0], out var ip) || !int.TryParse(parts[1], out int length)
            || length is < 1 or > 32)
            return "";
        byte[] bytes = ip.GetAddressBytes();
        for (int bit = length; bit < bytes.Length * 8; bit++)
            bytes[bit / 8] &= (byte)~(0x80 >> bit % 8);
        return $"{new IPAddress(bytes)}/{length}";
    }

    internal static bool Overlap(string first, string second) =>
        IPNetwork.TryParse(NetworkOf(first), out var a) && IPNetwork.TryParse(NetworkOf(second), out var b)
        && (a.Contains(b.BaseAddress) || b.Contains(a.BaseAddress));

    private async Task WriteFileAsync(
        string path, string content, string mode, string group, CancellationToken cancellationToken)
    {
        // Passed as input, not as an argument, because other users can see arguments and some of these hold secrets.
        var result = await runner.RunAsync("sudo",
            ["install", "-m", mode, "-o", "root", "-g", group, "/dev/stdin", path],
            cancellationToken: cancellationToken, standardInput: content.ReplaceLineEndings("\n"));
        result.EnsureSuccess($"Writing {path}");
    }

    private async Task<CommandResult> RunAsync(
        string action, string fileName, string[] arguments, CancellationToken cancellationToken)
    {
        var result = await runner.RunAsync(fileName, arguments, cancellationToken: cancellationToken);
        return result.EnsureSuccess(action);
    }

    private static string AccessPoint(RouterSettings settings, string country, string secret) => $"""
        # Written by "router setup". Changes here are lost the next time it runs.
        interface={settings.To}
        bridge={Bridge}
        driver=nl80211
        ctrl_interface=/run/router-wifi

        ssid2={Convert.ToHexString(Encoding.UTF8.GetBytes(settings.WifiName!)).ToLowerInvariant()}
        utf8_ssid=1
        ignore_broadcast_ssid={(settings.Hidden ? "1" : "0")}
        country_code={country}
        ieee80211d=1
        hw_mode={(settings.FiveGigahertz ? "a" : "g")}
        channel={(settings.FiveGigahertz ? "36" : "6")}
        ieee80211n=1
        ieee80211ac={(settings.FiveGigahertz ? "1" : "0")}
        wmm_enabled=1

        # WPA2-Enterprise: FreeRADIUS checks each person's name and password.
        auth_algs=1
        wpa=2
        wpa_key_mgmt=WPA-EAP
        rsn_pairwise=CCMP
        ieee8021x=1
        nas_identifier=router
        own_ip_addr={RadiusClientAddress}
        radius_client_addr={RadiusClientAddress}
        auth_server_addr=127.0.0.1
        auth_server_port=1812
        auth_server_shared_secret={secret}

        """;

    // Its own module, server and client, so that the machine's existing FreeRADIUS settings stay as they are.
    private const string RadiusModule = $$"""
        # Written by "router setup". Changes here are lost the next time it runs.
        eap router_eap {
            default_eap_type = peap
            timer_expire = 60
            max_sessions = ${max_requests}

            tls-config router_tls {
                private_key_file = {{Folder}}/server.key
                certificate_file = {{Folder}}/server.crt
                ca_file = {{Folder}}/ca.crt
                cipher_list = "DEFAULT"
                tls_min_version = "1.2"
                tls_max_version = "1.2"
            }

            peap {
                tls = router_tls
                default_eap_type = mschapv2
                virtual_server = router_inner
            }

            ttls {
                tls = router_tls
                default_eap_type = mschapv2
                virtual_server = router_inner
            }

            mschapv2 {
            }
        }

        """;

    private static string RadiusSite(string secret) => $$"""
        # Written by "router setup". Changes here are lost the next time it runs.
        client router {
            ipaddr = {{RadiusClientAddress}}
            secret = {{secret}}
            require_message_authenticator = yes
            virtual_server = router
        }

        server router {
            authorize {
                router_eap {
                    ok = return
                }
            }
            authenticate {
                router_eap
            }
            post-auth {
                # Tells hostapd who really signed in, when the device sent another name in the open.
                update {
                    &reply: += &session-state:
                }
            }
        }

        # Runs inside the encrypted connection. "files" is where radius-users keeps the names and passwords.
        server router_inner {
            authorize {
                mschap
                router_eap {
                    ok = return
                }
                files
                pap
            }
            authenticate {
                Auth-Type PAP {
                    pap
                }
                Auth-Type MS-CHAP {
                    mschap
                }
                # PEAP looks for it by this name.
                mschap
                router_eap
            }
            post-auth {
                update outer.session-state {
                    &User-Name := &request:User-Name
                }
            }
        }

        """;

    [GeneratedRegex(@"^\d{1,3}(\.\d{1,3}){3}/\d{1,2}$")]
    private static partial Regex AddressFormat();

    [GeneratedRegex(@"^\s+\* AP\s*$", RegexOptions.Multiline)]
    private static partial Regex AccessPointMode();

    [GeneratedRegex(@"^country (\w\w):", RegexOptions.Multiline)]
    private static partial Regex Country();

    [GeneratedRegex(@"^[0-9a-f]{2}(:[0-9a-f]{2}){5}$", RegexOptions.IgnoreCase)]
    private static partial Regex HardwareAddress();
}
