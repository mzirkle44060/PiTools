using System.Net;
using System.Net.Sockets;

namespace DotnetBash;

/// <summary>How a network port gets its address.</summary>
/// <param name="Automatic">Whether the network gives out the address. If so, there is no address or gateway here.</param>
/// <param name="Address">Such as "192.168.1.20/24", or empty.</param>
/// <param name="Gateway">The router's address, or empty for a network without internet.</param>
/// <param name="DnsServers">Empty to use the network's, if the address is automatic.</param>
public sealed record PortSettings(bool Automatic, string Address, string Gateway, IReadOnlyList<string> DnsServers)
{
    public static readonly PortSettings Default = new(true, "", "", []);
}

/// <param name="Network">The Wi-Fi network or stored connection that it uses, or null.</param>
/// <param name="Settings">Null if they can't be changed. Then <paramref name="Locked"/> says why.</param>
public sealed record PortDetails(
    NetworkPort Port, string? Network, string Gateway, IReadOnlyList<string> DnsServers, PortSettings? Settings, string? Locked);

/// <summary>Shows and changes the addresses of this machine's own network ports, through NetworkManager.</summary>
public sealed class PortManager(ICommandRunner runner)
{
    private static readonly string[] Properties =
        ["ipv4.method", "ipv4.addresses", "ipv4.gateway", "ipv4.dns", "ipv4.ignore-auto-dns"];

    private readonly NetworkUndo _undo = new(runner);
    private readonly RouterManager _router = new(runner);

    public async Task<IReadOnlyList<PortDetails>> GetAsync(CancellationToken cancellationToken = default)
    {
        var router = await _router.GetStatusAsync(cancellationToken);
        var ports = new List<PortDetails>();
        foreach (var port in await _router.GetPortsAsync(cancellationToken))
        {
            var values = await ShowDeviceAsync(port.Name, cancellationToken);
            string? locked = FindLock(port, router);
            string? profile = locked is null ? await FindProfileAsync(port, values, cancellationToken) : null;
            if (locked is null && profile is null)
                locked = port.IsWifi ? "Connect it to a Wi-Fi network first." : "Plug in its cable first.";
            ports.Add(new PortDetails(port, Value("GENERAL.CONNECTION"), Value("IP4.GATEWAY") ?? "",
                values.Where(v => v.Name.StartsWith("IP4.DNS")).Select(v => v.Value).ToList(),
                profile is null ? null : await ReadAsync(profile, cancellationToken), locked));

            string? Value(string name) => values.FirstOrDefault(v => v.Name == name).Value is { Length: > 0 } value && value != "--" ? value : null;
        }
        return ports;
    }

    /// <summary>
    /// Changes how a port gets its address. If the port is in use, the change undoes itself unless it is kept in time:
    /// see <see cref="NetworkUndo"/>. Returns whether it has to be kept.
    /// </summary>
    public async Task<bool> SetAsync(string portName, PortSettings settings, CancellationToken cancellationToken = default)
    {
        await _undo.ThrowIfWaitingAsync(cancellationToken);
        var router = await _router.GetStatusAsync(cancellationToken);
        var ports = await _router.GetPortsAsync(cancellationToken);
        var port = ports.FirstOrDefault(p => p.Name == portName) ?? throw new ArgumentException($"There is no network port {portName}.");
        if (FindLock(port, router) is string locked)
            throw new InvalidOperationException(locked);
        settings = Normalize(settings);
        Check(settings);

        if (!settings.Automatic)
        {
            foreach (var other in ports.Where(p => p.Name != portName))
            {
                if (other.Addresses.Any(a => a.Split('/')[0] == settings.Address.Split('/')[0]))
                    throw new ArgumentException($"{other.Name} already uses {settings.Address.Split('/')[0]}.");
                if (!other.Addresses.Any(a => RouterManager.Overlap(a, settings.Address)))
                    continue;
                // Two ports can be on one network, such as by cable and Wi-Fi. Then they share its router.
                var values = await ShowDeviceAsync(other.Name, cancellationToken);
                if (settings.Gateway.Length == 0 || values.All(v => v != ("IP4.GATEWAY", settings.Gateway)))
                    throw new ArgumentException($"{settings.Address} overlaps with the network on {other.Name}. "
                        + "If both are on the same network, give the same gateway.");
            }
            if (router is { On: true, Settings: { AccessPoint: false } shared } && RouterManager.Overlap(shared.Address, settings.Address))
                throw new ArgumentException($"{settings.Address} overlaps with the network that the router shares, {shared.Address}.");
            string address = settings.Address.Split('/')[0];
            if (port.Connected && port.Addresses.All(a => a.Split('/')[0] != address)
                && (await runner.RunAsync("ping", ["-c", "1", "-W", "1", "-I", portName, address], cancellationToken: cancellationToken)).Success)
                throw new ArgumentException($"Another device already uses {address}.");
        }

        string uuid = await FindProfileAsync(port, await ShowDeviceAsync(portName, cancellationToken), cancellationToken) ?? throw new InvalidOperationException(
            port.IsWifi ? $"{portName} isn't connected to a Wi-Fi network." : $"{portName} has no stored connection yet. Plug in its cable first.");
        string[] change = Options(settings);

        if (!port.Connected)
        {
            // Nobody can be cut off by this, so there is nothing to undo.
            await RunAsync("Saving the address", ["nmcli", "con", "modify", "uuid", uuid, .. change], cancellationToken);
            return false;
        }

        string[] before = Options(await ReadAsync(uuid, cancellationToken));
        await _undo.ScheduleAsync($"{portName} goes back to its previous address",
            // Temporary changes aren't stored, so a restart also brings back the previous address.
            undo: [["nmcli", "con", "modify", "--temporary", "uuid", uuid, .. before], ["nmcli", "--wait", "45", "con", "up", "uuid", uuid]],
            keep: [["nmcli", "con", "modify", "uuid", uuid, .. change]], cancellationToken);
        try
        {
            await RunAsync("Changing the address", ["nmcli", "con", "modify", "--temporary", "uuid", uuid, .. change], cancellationToken);
            await RunAsync("Changing the address", ["nmcli", "--wait", "45", "con", "up", "uuid", uuid], cancellationToken);
        }
        catch (CommandFailedException)
        {
            await _undo.UndoNowAsync(CancellationToken.None);
            throw;
        }
        return true;
    }

    /// <summary>Returns the stored settings of a port as NetworkManager's options, or none if it has no stored connection.</summary>
    internal async Task<string[]> GetOptionsAsync(NetworkPort port, CancellationToken cancellationToken)
    {
        string? uuid = await FindProfileAsync(port, await ShowDeviceAsync(port.Name, cancellationToken), cancellationToken);
        return uuid is null ? [] : Options(await ReadAsync(uuid, cancellationToken));
    }

    internal static void Check(PortSettings settings)
    {
        foreach (string server in settings.DnsServers)
            if (!RouterLan.IsServerAddress(server))
                throw new ArgumentException($"\"{server}\" isn't a DNS server's address. Use one like 1.1.1.1.");
        if (settings.Automatic)
            return;

        string[] parts = settings.Address.Split('/');
        if (parts.Length != 2 || !RouterLan.IsIPv4(parts[0]) || !int.TryParse(parts[1], out int length) || length is < 8 or > 30
            || parts[1] != length.ToString())
            throw new ArgumentException($"\"{settings.Address}\" isn't a usable address. Use one like 192.168.1.20/24.");
        uint mask = uint.MaxValue << (32 - length), address = RouterLan.ToNumber(IPAddress.Parse(parts[0]));
        if ((address & ~mask) == 0 || (address & ~mask) == ~mask || parts[0].StartsWith("127.") || address >> 28 >= 14 || address >> 24 == 0)
            throw new ArgumentException($"{parts[0]} can't be a machine's address on that network.");

        if (settings.Gateway.Length == 0)
            return;
        if (!RouterLan.IsIPv4(settings.Gateway) || (RouterLan.ToNumber(IPAddress.Parse(settings.Gateway)) & mask) != (address & mask))
            throw new ArgumentException($"\"{settings.Gateway}\" isn't a gateway on the network of {settings.Address}.");
        if (settings.Gateway == parts[0])
            throw new ArgumentException("The gateway is the router's address, so it can't be the same as this machine's.");
        if (settings.DnsServers.Count == 0)
            throw new ArgumentException("Give at least one DNS server. Without one, nothing can be found by name.");
    }

    private static PortSettings Normalize(PortSettings settings)
    {
        var servers = settings.DnsServers.Select(s => s.Trim()).Where(s => s.Length > 0).ToList();
        return settings.Automatic
            ? new PortSettings(true, "", "", servers)
            : new PortSettings(false, settings.Address.Trim(), settings.Gateway.Trim(), servers);
    }

    private static string[] Options(PortSettings settings) =>
    [
        "ipv4.method", settings.Automatic ? "auto" : "manual", "ipv4.addresses", settings.Address, "ipv4.gateway", settings.Gateway,
        "ipv4.dns", string.Join(',', settings.DnsServers.Where(s => !s.Contains(':'))),
        "ipv6.dns", string.Join(',', settings.DnsServers.Where(s => s.Contains(':'))),
        "ipv4.ignore-auto-dns", settings.DnsServers.Count > 0 ? "yes" : "no"
    ];

    private async Task<PortSettings> ReadAsync(string uuid, CancellationToken cancellationToken)
    {
        var result = await RunAsync("Reading the address",
            ["nmcli", "-e", "no", "-g", string.Join(',', Properties.Append("ipv6.dns")), "con", "show", "uuid", uuid], cancellationToken);
        string[] v = result.StandardOutput.TrimEnd('\n').Split('\n');
        if (v.Length < Properties.Length)
            throw new InvalidOperationException("NetworkManager's settings for this port can't be read.");
        return new PortSettings(v[0] != "manual", v[1], v[2],
            [.. (v[3] + "," + v.ElementAtOrDefault(5)).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)]);
    }

    private static string? FindLock(NetworkPort port, RouterStatus router) =>
        router is not { On: true, Settings: { } settings } ? null
        : port.Name == settings.To ? "The router shares through it. Turn the router off to change it."
        : settings.AccessPoint && port.Name == settings.From ? "It is part of the access point. Turn the access point off to change it."
        : null;

    private async Task<List<(string Name, string Value)>> ShowDeviceAsync(string port, CancellationToken cancellationToken)
    {
        var result = await runner.RunAsync("nmcli",
            ["-e", "no", "-t", "-f", "GENERAL.CONNECTION,GENERAL.CON-UUID,IP4", "device", "show", port], cancellationToken: cancellationToken);
        return result.EnsureSuccess($"Reading {port}").StandardOutput.Split('\n').Select(l => l.Split(':', 2))
            .Where(f => f.Length == 2).Select(f => (f[0], f[1])).ToList();
    }

    /// <summary>Returns the connection that a port uses, or the one it will use when its cable is plugged in.</summary>
    private async Task<string?> FindProfileAsync(
        NetworkPort port, List<(string Name, string Value)> values, CancellationToken cancellationToken)
    {
        string active = values.FirstOrDefault(v => v.Name == "GENERAL.CON-UUID").Value ?? "";
        if (Guid.TryParse(active, out _))
            return active;
        if (port.IsWifi)
            return null;

        var list = await RunAsync("Listing connections", ["nmcli", "-t", "-f", "UUID,TYPE,ACTIVE", "con"], cancellationToken);
        var fitting = new List<string>();
        foreach (string[] f in list.StandardOutput.Split('\n').Select(l => l.Split(':')).Where(f => f is [_, "802-3-ethernet", "no"]))
        {
            var show = await RunAsync("Reading a connection",
                ["nmcli", "-e", "no", "-g", "connection.interface-name,match.interface-name", "con", "show", "uuid", f[0]], cancellationToken);
            string[] names = show.StandardOutput.Split([',', '\n', ' '], StringSplitOptions.RemoveEmptyEntries);
            if (names.Length == 0 || names.Contains(port.Name))
                fitting.Add(f[0]);
        }
        // With several, only NetworkManager knows which one it would use.
        return fitting.Count == 1 ? fitting[0] : null;
    }

    private async Task<CommandResult> RunAsync(string action, string[] command, CancellationToken cancellationToken)
    {
        var result = await runner.RunAsync("sudo", command, cancellationToken: cancellationToken);
        return result.EnsureSuccess(action);
    }
}
