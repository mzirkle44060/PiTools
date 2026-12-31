using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DotnetBash;

/// <summary>Something that waits for connections.</summary>
/// <param name="Tcp">TCP, or else UDP.</param>
/// <param name="Program">What waits there.</param>
/// <param name="Hint">What it is for, or null if that isn't known.</param>
public sealed record OpenPort(int Port, bool Tcp, string Program, string? Hint);

/// <summary>A port that others may connect to while the firewall is on.</summary>
/// <param name="Anywhere">From anywhere, or else only from the local network.</param>
public sealed record FirewallRule(int Port, bool Tcp, bool Anywhere);

/// <param name="Other">The name of another firewall that is in use, or null.</param>
/// <param name="Open">What others could reach without the firewall.</param>
/// <param name="Rules">What is let through, or if the firewall is off, what was before.</param>
public sealed record FirewallStatus(bool On, string? Other, IReadOnlyList<OpenPort> Open, IReadOnlyList<FirewallRule> Rules);

/// <summary>
/// Blocks all connections to this machine but those that are let through. What this machine connects to itself, and what
/// it passes on as a router, isn't affected. Needs to run as root.
/// </summary>
/// <remarks>It has a table of its own in nftables, and leaves those of the router, Docker and others alone.</remarks>
public sealed partial class FirewallManager(ICommandRunner runner)
{
    internal const string Table = "pi_firewall";
    private const string ServiceName = "pi-firewall.service";
    private const string RulesPath = "/etc/dotnet-linux-utils/firewall.json";
    // Gone after a restart, which undoes a change that nobody kept.
    private const string WaitingPath = "/run/dotnet-linux-utils/firewall.json";
    private const string BeforePath = "/run/dotnet-linux-utils/firewall-before.nft";

    private readonly NetworkUndo _undo = new(runner);

    /// <param name="On">Whether the firewall is turned on at every start.</param>
    private sealed record Stored(bool On, IReadOnlyList<FirewallRule> Rules);

    public async Task<FirewallStatus> GetAsync(CancellationToken cancellationToken = default)
    {
        bool on = await IsOnAsync(cancellationToken);
        // While a change waits, what is in use isn't what is stored.
        var stored = (on ? ReadStored(WaitingPath) : null) ?? ReadStored(RulesPath);
        return new FirewallStatus(on, await FindOtherAsync(cancellationToken), await GetOpenPortsAsync(cancellationToken), stored?.Rules ?? []);
    }

    /// <summary>
    /// Turns the firewall on, or changes what it lets through. It undoes itself unless it is kept in time: see
    /// <see cref="NetworkUndo"/>.
    /// </summary>
    public async Task SetAsync(IReadOnlyList<FirewallRule> rules, CancellationToken cancellationToken = default)
    {
        await _undo.ThrowIfWaitingAsync(cancellationToken);
        rules = Check(rules);
        if (await FindOtherAsync(cancellationToken) is { } other)
            throw new InvalidOperationException($"{other} is in use as a firewall already. Two of them get in each other's way, so turn that off first.");
        int ssh = await new SshManager(runner).GetPortAsync(cancellationToken);
        if (!rules.Any(r => r.Tcp && (r.Port == ssh || r.Port == WebDevKitManager.HttpsPort)))
            throw new ArgumentException($"Let SSH (port {ssh}) or this web app (port {WebDevKitManager.HttpsPort}) through. Otherwise nobody can reach this machine any more.");

        string script = Script(WithWebApp(rules), LocalPrefixes());
        await LoadAsync(script, checkOnly: true, cancellationToken);

        RootFile.MakeFolder("/run/dotnet-linux-utils", everybodyReads: true);
        string before = await IsOnAsync(cancellationToken)
            ? (await runner.RunAsync("nft", ["list", "table", "inet", Table], cancellationToken: cancellationToken)).EnsureSuccess("Reading the firewall").StandardOutput : "";
        RootFile.Write(BeforePath, Reset + before);
        RootFile.Write(WaitingPath, JsonSerializer.Serialize(new Stored(true, rules)));
        await _undo.ScheduleAsync(before == "" ? "the firewall turns off" : "the firewall goes back to what it let through before",
            undo: [["nft", "-f", BeforePath], ["rm", "-f", WaitingPath]],
            keep: [["install", "-D", "-m", "600", WaitingPath, RulesPath], ["systemctl", "enable", ServiceName], ["rm", "-f", WaitingPath]], cancellationToken);
        try
        {
            await LoadAsync(script, checkOnly: false, cancellationToken);
        }
        catch (CommandFailedException)
        {
            await _undo.UndoNowAsync(CancellationToken.None);
            throw;
        }
    }

    /// <summary>Turns the firewall off for good. Nobody can be cut off by that, so it applies at once.</summary>
    public async Task TurnOffAsync(CancellationToken cancellationToken = default)
    {
        await _undo.ThrowIfWaitingAsync(cancellationToken);
        await LoadAsync(Reset, checkOnly: false, cancellationToken);
        (await runner.RunAsync("systemctl", ["disable", ServiceName], cancellationToken: cancellationToken)).EnsureSuccess("Turning the firewall off");
        if (ReadStored(RulesPath) is { } stored)
            RootFile.Write(RulesPath, JsonSerializer.Serialize(stored with { On = false }));
    }

    /// <summary>Turns the firewall on when this machine starts. systemd runs it, see Packaging/pi-firewall.service.</summary>
    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        if (ReadStored(RulesPath) is { On: true } stored)
            await LoadAsync(Script(WithWebApp(stored.Rules), LocalPrefixes()), checkOnly: false, cancellationToken);
    }

    /// <summary>Returns the ports that others can reach if no firewall is in the way.</summary>
    public async Task<IReadOnlyList<OpenPort>> GetOpenPortsAsync(CancellationToken cancellationToken = default) =>
        ParsePorts((await runner.RunAsync("ss", ["-Htulnp"], cancellationToken: cancellationToken)).EnsureSuccess("Reading the open ports").StandardOutput)
            // They follow the web app's own port. See WithWebApp.
            .Where(p => !(IsStandard(p.Port) && p.Tcp && p.Program == "DotnetLinuxWeb"))
            .Select(p => p.Port == WebDevKitManager.HttpsPort && p.Tcp && WebAddress.StandardWorks ? p with { Hint = "This web app, also on ports 80 and 443" } : p).ToList();

    private static bool IsStandard(int port) => port is WebAddress.StandardHttpPort or WebAddress.StandardHttpsPort;

    /// <summary>Whoever may reach the web app on its own port may do so on the usual ones too, if it uses them.</summary>
    private static IReadOnlyList<FirewallRule> WithWebApp(IReadOnlyList<FirewallRule> rules) =>
        !WebAddress.StandardWanted || rules.FirstOrDefault(r => r.Tcp && r.Port == WebDevKitManager.HttpsPort) is not { } web ? rules
            : [.. rules.Where(r => !(r.Tcp && IsStandard(r.Port))), web with { Port = WebAddress.StandardHttpPort }, web with { Port = WebAddress.StandardHttpsPort }];

    /// <summary>
    /// Parses lines such as "tcp LISTEN 0 128 0.0.0.0:22 0.0.0.0:* users:(("sshd",pid=1,fd=3))". Leaves out what only this
    /// machine itself can reach.
    /// </summary>
    public static IReadOnlyList<OpenPort> ParsePorts(string output)
    {
        var ports = new List<OpenPort>();
        foreach (string line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            string[] fields = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            int colon = fields.Length < 5 ? -1 : fields[4].LastIndexOf(':');
            if (colon < 0 || !int.TryParse(fields[4].AsSpan(colon + 1), NumberStyles.None, CultureInfo.InvariantCulture, out int port))
                continue;
            // Such as "[::1]" or "10.0.0.5%eth0".
            string address = fields[4][..colon].Trim('[', ']').Split('%')[0];
            if (IPAddress.TryParse(address, out var ip) && IPAddress.IsLoopback(ip))
                continue;
            bool tcp = fields[0] == "tcp";
            string program = ProgramName().Match(line) is { Success: true } name ? name.Groups[1].Value : "";
            // Many programs also use a passing UDP port to ask something. Nobody can use those to get in.
            if (!tcp && port >= 32768 && Hint(port, tcp, program) is null)
                continue;
            ports.Add(new OpenPort(port, tcp, program == "" ? "the system" : program, Hint(port, tcp, program)));
        }
        return ports.DistinctBy(p => (p.Port, p.Tcp)).OrderBy(p => p.Port).ThenByDescending(p => p.Tcp).ToList();
    }

    private static string? Hint(int port, bool tcp, string program) => (port, tcp) switch
    {
        (WebDevKitManager.HttpsPort, true) => "This web app",
        (WebDevKitManager.HttpPort, true) => "Sends browsers on to this web app",
        (22, true) => "SSH, for logging in",
        (53, _) => "Names, for the router's network",
        (67, false) => "Addresses, for the router's network",
        (68 or 546, false) => "Gets this machine its address. Always let through",
        (80, true) or (443, true) => "A website",
        (111, _) => "Only for sharing folders with NFS. If you don't do that: sudo systemctl disable --now rpcbind.socket rpcbind.service",
        (139 or 445, true) or (137 or 138, false) => "Shares folders with Windows",
        (631, _) => "Printing",
        (1812 or 1813, false) => "FreeRADIUS, for Wi-Fi logins",
        (1883 or 8883, true) => "MQTT, for smart home devices",
        (2049, true) => "Shares folders with NFS",
        (3306, true) => "MariaDB or MySQL. Rarely needed by other machines",
        (3389, true) => "Remote desktop",
        (5353, false) => "Finds machines by names such as pi.local. Always let through from the local network",
        (5432, true) => "PostgreSQL. Rarely needed by other machines",
        (5672 or 15672 or 25672 or 4369, true) => "RabbitMQ",
        (5900, true) => "Remote desktop (VNC)",
        (6379, true) => "Redis. Has no password unless you set one",
        (8086 or 8088, true) => "InfluxDB",
        (27017, true) => "MongoDB. Has no password unless you set one",
        (41641, false) => "Tailscale",
        (51820, false) => "WireGuard",
        _ => program switch { "node" => "A Node.js program", "dotnet" => "A .NET program", "docker-proxy" => "A container", _ => null }
    };

    private static IReadOnlyList<FirewallRule> Check(IReadOnlyList<FirewallRule> rules)
    {
        if (rules.Count > 200 || rules.Any(r => r.Port is < 1 or > 65535))
            throw new ArgumentException("Ports are numbers from 1 to 65535.");
        // Anywhere wins if a port is there twice.
        return rules.OrderByDescending(r => r.Anywhere).DistinctBy(r => (r.Port, r.Tcp)).OrderBy(r => r.Port).ToList();
    }

    // Making it first means that deleting it never fails.
    private const string Reset = $"table inet {Table}\ndelete table inet {Table}\n";

    /// <summary>Returns the rules for nft. It replaces the old ones in one step.</summary>
    /// <param name="prefixes">This machine's own IPv6 networks. Devices at home use such addresses too.</param>
    public static string Script(IReadOnlyList<FirewallRule> rules, IReadOnlyList<string> prefixes)
    {
        string Ports(bool tcp, bool anywhere) => string.Join(", ", rules.Where(r => r.Tcp == tcp && r.Anywhere == anywhere).Select(r => r.Port));
        string Allow(string from, bool tcp, bool anywhere) =>
            Ports(tcp, anywhere) is { Length: > 0 } ports ? $"    {from}{(tcp ? "tcp" : "udp")} dport {{ {ports} }} accept\n" : "";
        const string from4 = "ip saddr @local4 ", from6 = "ip6 saddr @local6 ";
        return $$"""
            {{Reset}}table inet {{Table}} {
              set local4 {
                type ipv4_addr
                flags interval
                elements = { 10.0.0.0/8, 172.16.0.0/12, 192.168.0.0/16, 169.254.0.0/16, 100.64.0.0/10 }
              }
              set local6 {
                type ipv6_addr
                flags interval
                elements = { {{string.Join(", ", new[] { "fe80::/10", "fc00::/7" }.Concat(prefixes))}} }
              }
              chain input {
                type filter hook input priority filter; policy accept;
                iifname "lo" accept
                ct direction reply ct state established,related accept
                meta l4proto { icmp, ipv6-icmp, igmp } accept
                udp dport { 67, 68, 546 } accept
                {{from4}}udp dport { 53, 5353 } accept
                {{from6}}udp dport { 53, 5353 } accept
                {{from4}}tcp dport 53 accept

            """.ReplaceLineEndings("\n")
            // Only answers to this machine's own connections are let through above. Those from others have to match a rule
            // all the time, so that a mistake shows at once, and not only when somebody connects again.
            + Allow(from4, true, false) + Allow(from6, true, false) + Allow(from4, false, false) + Allow(from6, false, false)
            + Allow("", true, true) + Allow("", false, true)
            + "    drop\n  }\n}\n";
    }

    /// <summary>Returns the public IPv6 networks that this machine is in. Devices at home have such addresses too.</summary>
    internal static IReadOnlyList<string> LocalPrefixes() => NetworkInterface.GetAllNetworkInterfaces()
        .Where(i => i.OperationalStatus == OperationalStatus.Up).SelectMany(i => i.GetIPProperties().UnicastAddresses)
        .Where(a => a.Address.AddressFamily == AddressFamily.InterNetworkV6 && !a.Address.IsIPv6LinkLocal && !a.Address.IsIPv6UniqueLocal
            && !IPAddress.IsLoopback(a.Address) && a.PrefixLength is >= 48 and <= 64)
        .Select(a => new IPNetwork(Mask(a.Address, a.PrefixLength), a.PrefixLength).ToString()).Distinct().ToList();

    private static IPAddress Mask(IPAddress address, int length)
    {
        byte[] bytes = address.GetAddressBytes();
        for (int bit = length; bit < 128; bit++)
            bytes[bit / 8] &= (byte)~(0x80 >> bit % 8);
        return new IPAddress(bytes);
    }

    private async Task<bool> IsOnAsync(CancellationToken cancellationToken) =>
        (await runner.RunAsync("nft", ["list", "table", "inet", Table], cancellationToken: cancellationToken)).Success;

    private async Task<string?> FindOtherAsync(CancellationToken cancellationToken)
    {
        if (File.Exists("/etc/ufw/ufw.conf") && (await File.ReadAllLinesAsync("/etc/ufw/ufw.conf", cancellationToken)).Contains("ENABLED=yes"))
            return "ufw";
        return (await runner.RunAsync("systemctl", ["is-active", "firewalld"], cancellationToken: cancellationToken)).Success ? "firewalld" : null;
    }

    private async Task LoadAsync(string script, bool checkOnly, CancellationToken cancellationToken)
    {
        var result = await runner.RunAsync("nft", checkOnly ? ["-c", "-f", "/dev/stdin"] : ["-f", "/dev/stdin"], cancellationToken: cancellationToken, standardInput: script);
        if (result.ExitCode == BashExecutor.NotStartedExitCode)
            throw new InvalidOperationException("This needs nft, which isn't installed. Install it with: sudo apt install nftables");
        result.EnsureSuccess("Setting up the firewall");
    }

    private static Stored? ReadStored(string path) => File.Exists(path) ? JsonSerializer.Deserialize<Stored>(File.ReadAllText(path)) : null;

    [GeneratedRegex(@"users:\(\(""([^""]+)""")]
    private static partial Regex ProgramName();
}
