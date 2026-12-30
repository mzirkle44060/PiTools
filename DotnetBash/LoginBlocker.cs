using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text.Json.Nodes;

namespace DotnetBash;

/// <param name="Left">How much longer.</param>
public sealed record BlockedAddress(string Address, TimeSpan Left);

/// <summary>
/// Keeps addresses out for a while that guess passwords over SSH. Leaves the local network alone, so that nobody locks
/// themselves out with a few typos. Needs to run as root.
/// </summary>
public sealed class LoginBlocker(ICommandRunner runner)
{
    private const string Table = "pi_blocker";
    private const string ServiceName = "pi-blocker.service";

    private const int Tries = 5;
    private static readonly TimeSpan Within = TimeSpan.FromMinutes(10);
    // Longer each time.
    private static readonly TimeSpan[] Times = [TimeSpan.FromHours(1), TimeSpan.FromDays(1), TimeSpan.FromDays(7)];

    public async Task<bool> IsOnAsync(CancellationToken cancellationToken = default) =>
        (await runner.RunAsync("systemctl", ["is-active", ServiceName], cancellationToken: cancellationToken)).StandardOutput.Trim() == "active";

    public async Task SetAsync(bool on, CancellationToken cancellationToken = default)
    {
        (await runner.RunAsync("systemctl", [on ? "enable" : "disable", "--now", ServiceName], cancellationToken: cancellationToken))
            .EnsureSuccess("Changing the blocking");
        if (!on)
            await LoadAsync($"table inet {Table}\ndelete table inet {Table}\n", cancellationToken);
    }

    public async Task<IReadOnlyList<BlockedAddress>> GetBlockedAsync(CancellationToken cancellationToken = default)
    {
        var blocked = new List<BlockedAddress>();
        foreach (string set in new[] { "blocked4", "blocked6" })
        {
            var result = await runner.RunAsync("nft", ["-j", "list", "set", "inet", Table, set], cancellationToken: cancellationToken);
            if (result.Success)
                blocked.AddRange(ParseSet(result.StandardOutput));
        }
        return blocked;
    }

    /// <summary>Parses nft's JSON, with elements such as {"elem": {"val": "1.2.3.4", "timeout": 3600, "expires": 3500}}.</summary>
    public static IEnumerable<BlockedAddress> ParseSet(string json) =>
        ((JsonNode.Parse(json)?["nftables"] as JsonArray ?? []).Select(n => n?["set"]).OfType<JsonNode>().FirstOrDefault()?["elem"] as JsonArray ?? [])
            .Select(e => e?["elem"]).OfType<JsonNode>()
            .Select(e => new BlockedAddress((string)e["val"]!, TimeSpan.FromSeconds((double?)e["expires"] ?? 0)));

    public async Task UnblockAsync(string address, CancellationToken cancellationToken = default)
    {
        if (!IPAddress.TryParse(address, out var ip))
            throw new ArgumentException("That isn't an address.");
        (await runner.RunAsync("nft", ["delete", "element", "inet", Table, SetFor(ip), $"{{ {ip} }}"], cancellationToken: cancellationToken))
            .EnsureSuccess("Unblocking the address");
    }

    /// <summary>Follows SSH's log and blocks addresses until it is stopped. systemd runs it, see Packaging/pi-blocker.service.</summary>
    public async Task RunAsync(Action<string> log, CancellationToken cancellationToken)
    {
        // Doesn't touch the sets if they are there, so that a restart of this service forgets nobody.
        await LoadAsync($$"""
            table inet {{Table}} {
              set blocked4 { type ipv4_addr; flags timeout; size 65535; }
              set blocked6 { type ipv6_addr; flags timeout; size 65535; }
              chain input { type filter hook input priority filter - 10; policy accept; }
            }
            flush chain inet {{Table}} input
            add rule inet {{Table}} input ip saddr @blocked4 drop
            add rule inet {{Table}} input ip6 saddr @blocked6 drop

            """, cancellationToken);

        var start = new ProcessStartInfo("journalctl", ["-f", "-n", "0", "-t", "sshd", "-t", "sshd-session", "-o", "short-unix", "-q"]) { RedirectStandardOutput = true };
        using var journal = Process.Start(start) ?? throw new InvalidOperationException("journalctl didn't start.");
        try
        {
            var failures = new Dictionary<string, List<DateTimeOffset>>();
            var blocks = new Dictionary<string, (int Count, DateTimeOffset Last)>();
            var found = new SshManager.SshFailures();
            var own = FirewallManager.LocalPrefixes().Select(IPNetwork.Parse).ToList();
            log("Watching the logins over SSH");
            while (await journal.StandardOutput.ReadLineAsync(cancellationToken) is { } line)
            {
                if (found.Read(line) is not var (_, text) || !IPAddress.TryParse(text, out var address) || IsLocal(address) || own.Any(n => n.Contains(address)))
                    continue;
                if (address.IsIPv4MappedToIPv6)
                    address = address.MapToIPv4();
                var now = DateTimeOffset.Now;
                string key = address.ToString();
                var times = failures.TryGetValue(key, out var known) ? known : failures[key] = [];
                times.Add(now);
                times.RemoveAll(t => now - t > Within);
                if (times.Count < Tries)
                {
                    // An attacker with many addresses shouldn't fill the memory.
                    if (failures.Count > 10_000)
                        failures = failures.Where(f => now - f.Value[^1] <= Within).ToDictionary();
                    continue;
                }
                failures.Remove(key);
                blocks = blocks.Where(b => now - b.Value.Last < TimeSpan.FromDays(30)).ToDictionary();
                int before = blocks.TryGetValue(key, out var earlier) ? earlier.Count : 0;
                var time = Times[Math.Min(before, Times.Length - 1)];
                blocks[key] = (before + 1, now);
                var result = await runner.RunAsync("nft", ["add", "element", "inet", Table, SetFor(address),
                    string.Create(CultureInfo.InvariantCulture, $"{{ {key} timeout {(int)time.TotalSeconds}s }}")], cancellationToken: cancellationToken);
                log(result.Success ? $"Blocked {key} for {HealthReader.FormatDuration(time)}" : $"Blocking {key} failed: {result.StandardError.Trim()}");
            }
        }
        finally
        {
            if (!journal.HasExited)
                journal.Kill();
        }
        // Lets systemd start it again.
        cancellationToken.ThrowIfCancellationRequested();
        throw new InvalidOperationException("The system log can't be followed any more.");
    }

    /// <summary>Whether an address is in a home or company network, or this machine itself.</summary>
    public static bool IsLocal(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
            address = address.MapToIPv4();
        if (IPAddress.IsLoopback(address))
            return true;
        if (address.AddressFamily == AddressFamily.InterNetworkV6)
            return address.IsIPv6LinkLocal || address.IsIPv6UniqueLocal;
        byte[] b = address.GetAddressBytes();
        return b[0] == 10 || b[0] == 172 && b[1] is >= 16 and < 32 || b[0] == 192 && b[1] == 168 || b[0] == 169 && b[1] == 254
            // Tailscale and other private networks over the internet.
            || b[0] == 100 && b[1] is >= 64 and < 128;
    }

    private static string SetFor(IPAddress address) => address.AddressFamily == AddressFamily.InterNetwork ? "blocked4" : "blocked6";

    private async Task LoadAsync(string script, CancellationToken cancellationToken) =>
        (await runner.RunAsync("nft", ["-f", "/dev/stdin"], cancellationToken: cancellationToken,
            // nft doesn't take the line endings of Windows, which the source has if it was built there.
            standardInput: script.ReplaceLineEndings("\n"))).EnsureSuccess("Setting up the blocking");
}

/// <param name="Ssh">Null if there is no SSH server.</param>
public sealed record SecurityOverview(
    SshStatus? Ssh, SshActivity Activity, FirewallStatus Firewall, bool Blocking, IReadOnlyList<BlockedAddress> Blocked);
