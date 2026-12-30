using System.Net;
using System.Text.RegularExpressions;

namespace DotnetBash;

/// <param name="HardwareAddress">Identifies the device, such as "3c:22:fb:01:02:03".</param>
/// <param name="Name">What to call it on the network, or empty.</param>
public sealed record RouterReservation(string HardwareAddress, string Address, string Name);

/// <summary>What the router tells the devices behind it: their addresses (DHCP) and how to look up names (DNS).</summary>
/// <param name="DnsServers">Where to look up names, or empty to use the same servers as this machine.</param>
/// <param name="Domain">Lets devices find each other by name, such as "printer.lan". Empty for no such names.</param>
/// <param name="FirstAddress">The first address to give out, or null to let NetworkManager choose the range.</param>
/// <param name="LeaseMinutes">How long a device may keep its address before asking again.</param>
/// <param name="Reservations">The devices that always get the same address.</param>
public sealed partial record RouterLan(
    IReadOnlyList<string> DnsServers, string Domain, string? FirstAddress, string? LastAddress, int LeaseMinutes,
    IReadOnlyList<RouterReservation> Reservations)
{
    public static readonly RouterLan Default = new([], "lan", null, null, 60, []);

    /// <summary>Adds a reservation, or replaces the one that the device already has.</summary>
    public RouterLan Reserve(RouterReservation reservation) => this with
    {
        Reservations = [.. Reservations.Where(r => r.HardwareAddress != reservation.HardwareAddress), reservation]
    };

    /// <summary>Returns the same settings written in one way, for comparing and saving.</summary>
    public RouterLan Normalize() => this with
    {
        DnsServers = [.. DnsServers.Select(s => s.Trim()).Where(s => s.Length > 0)],
        Domain = Domain.Trim().ToLowerInvariant(),
        FirstAddress = string.IsNullOrWhiteSpace(FirstAddress) ? null : FirstAddress.Trim(),
        LastAddress = string.IsNullOrWhiteSpace(LastAddress) ? null : LastAddress.Trim(),
        Reservations = [.. Reservations
            .Select(r => new RouterReservation(r.HardwareAddress.Trim().ToLowerInvariant(), r.Address.Trim(), r.Name.Trim().ToLowerInvariant()))
            .OrderBy(r => IPAddress.TryParse(r.Address, out var ip) ? ToNumber(ip) : 0)]
    };

    /// <summary>Throws if these settings can't work with the router's address, such as "192.168.50.1/24".</summary>
    internal void Check(string routerAddress, string machineName)
    {
        string own = routerAddress.Split('/')[0];
        int length = int.Parse(routerAddress.Split('/')[1]);
        uint mask = uint.MaxValue << (32 - length), first = ToNumber(IPAddress.Parse(own)) & mask, last = first | ~mask;

        uint CheckAddress(string address)
        {
            if (!IsIPv4(address))
                throw new ArgumentException($"\"{address}\" isn't an address. Use one like {ToAddress(first + 20)}.");
            uint number = ToNumber(IPAddress.Parse(address));
            if (number <= first || number >= last)
                throw new ArgumentException(
                    $"{address} isn't on the router's network. Use {ToAddress(first + 1)} to {ToAddress(last - 1)}.");
            return number;
        }

        foreach (string server in DnsServers)
        {
            if (!IsServerAddress(server))
                throw new ArgumentException($"\"{server}\" isn't a DNS server's address. Use one like 1.1.1.1.");
            if (server == own)
                throw new ArgumentException($"{server} is the router itself, which would ask itself forever. Give the server it should ask.");
        }
        if (DnsServers.Count > 4)
            throw new ArgumentException("Give at most 4 DNS servers.");

        if (Domain.Length > 0 && (!DomainName().IsMatch(Domain) || Domain.Length > 100))
            throw new ArgumentException($"\"{Domain}\" isn't a usable ending for names. Use one like lan.");
        if (Domain == "local" || Domain.EndsWith(".local"))
            throw new ArgumentException("Names ending in .local belong to another system that devices already use. Use one like lan.");

        if (FirstAddress is null != LastAddress is null)
            throw new ArgumentException("Give both the first and the last address, or neither.");
        if (FirstAddress is not null)
        {
            uint from = CheckAddress(FirstAddress), to = CheckAddress(LastAddress!), self = ToNumber(IPAddress.Parse(own));
            if (from > to)
                throw new ArgumentException("The first address has to come before the last.");
            if (from <= self && self <= to)
                throw new ArgumentException($"The addresses to give out can't include the router's own, {own}.");
        }
        if (LeaseMinutes is < 2 or > 525600)
            throw new ArgumentException("Devices can keep an address for 2 minutes to a year (525600 minutes).");

        foreach (var reservation in Reservations)
        {
            if (!HardwareAddressFormat().IsMatch(reservation.HardwareAddress))
                throw new ArgumentException($"\"{reservation.HardwareAddress}\" isn't a hardware address. Use one like 3c:22:fb:01:02:03.");
            CheckAddress(reservation.Address);
            if (reservation.Address == own)
                throw new ArgumentException($"{own} is the router's own address.");
            if (reservation.Name.Length > 0 && !Label().IsMatch(reservation.Name))
                throw new ArgumentException($"\"{reservation.Name}\" can't be a device's name. Use letters, digits and hyphens.");
            if (reservation.Name.Equals(machineName, StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException($"{reservation.Name} is this machine's own name.");
        }
        CheckUnique(r => r.HardwareAddress, "has more than one reserved address");
        CheckUnique(r => r.Address, "is reserved for more than one device");
        CheckUnique(r => r.Name, "is the name of more than one device");

        void CheckUnique(Func<RouterReservation, string> select, string problem)
        {
            var twice = Reservations.Select(select).Where(v => v.Length > 0).GroupBy(v => v).FirstOrDefault(g => g.Count() > 1);
            if (twice is not null)
                throw new ArgumentException($"{twice.Key} {problem}.");
        }
    }

    /// <summary>Returns the settings for dnsmasq, which NetworkManager runs while it shares a connection.</summary>
    internal string FormatDnsmasq(string routerAddress, string machineName)
    {
        string own = routerAddress.Split('/')[0];
        string machine = machineName.ToLowerInvariant();
        var lines = new List<string> { "# Written by \"router\". It is removed when the router is turned off." };
        if (DnsServers.Count > 0)
            lines.AddRange(["no-resolv", .. DnsServers.Select(s => $"server={s}")]);
        if (Domain.Length > 0)
            // "local" keeps lookups for these names from going out to the internet.
            lines.AddRange([$"domain={Domain}", $"local=/{Domain}/"]);
        if (Label().IsMatch(machine))
            lines.Add($"host-record={machine},{(Domain.Length > 0 ? $"{machine}.{Domain}," : "")}{own}");
        lines.AddRange(Reservations.Select(r =>
            $"dhcp-host={r.HardwareAddress},{r.Address}{(r.Name.Length > 0 ? $",{r.Name}" : "")}"));
        return string.Join('\n', lines) + "\n";
    }

    internal static bool IsServerAddress(string text) => text is not ("0.0.0.0" or "::")
        && (IsIPv4(text) || text.Contains(':') && !text.Contains('%') && IPAddress.TryParse(text, out _));

    internal static bool IsIPv4(string text) => IPAddress.TryParse(text, out var ip)
        && ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork && ip.ToString() == text;

    internal static uint ToNumber(IPAddress address) =>
        address.GetAddressBytes() is { Length: 4 } bytes ? System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(bytes) : 0;

    private static string ToAddress(uint number) => $"{number >> 24}.{number >> 16 & 255}.{number >> 8 & 255}.{number & 255}";

    [GeneratedRegex(@"^[0-9a-f]{2}(:[0-9a-f]{2}){5}\z")]
    private static partial Regex HardwareAddressFormat();

    [GeneratedRegex(@"^[a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?\z")]
    private static partial Regex Label();

    [GeneratedRegex(@"^[a-z0-9]([a-z0-9-]*[a-z0-9])?(\.[a-z0-9]([a-z0-9-]*[a-z0-9])?)*\z")]
    private static partial Regex DomainName();
}
