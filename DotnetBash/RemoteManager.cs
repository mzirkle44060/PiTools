using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json.Nodes;

namespace DotnetBash;

public enum RemoteState { NotInstalled, Installing, NeedsLogin, Off, Connecting, Connected }

/// <summary>Another device in the same private network.</summary>
/// <param name="LastSeen">When it was last there, or null if it is there now or nobody knows.</param>
public sealed record RemoteDevice(string Name, string Address, string System, bool Online, DateTimeOffset? LastSeen);

/// <param name="LoginUrl">Where somebody has to log in to add this machine, or null.</param>
/// <param name="Name">This machine's full name in the network.</param>
/// <param name="Account">Who the network belongs to.</param>
/// <param name="LoginEnds">When this machine has to log in again, or null if never.</param>
/// <param name="HomeNetwork">This machine's own network, such as "10.0.0.0/24", or null.</param>
/// <param name="SharesHome">Whether the other devices can reach that network through this machine.</param>
/// <param name="ExitNode">Whether they can use this machine's internet connection.</param>
/// <param name="NeedsApproval">Whether one of these two waits until the owner allows it on Tailscale's page.</param>
/// <param name="Problem">What Tailscale or the installation complains about, or null.</param>
/// <param name="Output">The end of what the installation said, if it runs or failed.</param>
public sealed record RemoteStatus(
    RemoteState State, string? LoginUrl = null, string Name = "", IReadOnlyList<string>? Addresses = null, string Account = "",
    DateTimeOffset? LoginEnds = null, string? HomeNetwork = null, bool SharesHome = false, bool ExitNode = false, bool NeedsApproval = false,
    IReadOnlyList<RemoteDevice>? Devices = null, string? Problem = null, string? Output = null);

/// <summary>
/// Makes this machine reachable from anywhere with Tailscale, which connects somebody's own devices in a private network,
/// without opening anything on the router at home. Changing needs to run as root.
/// </summary>
public sealed class RemoteManager(ICommandRunner runner)
{
    private const string UnitName = "pi-remote";
    private const string Program = "/opt/dotnet-linux-utils/DotnetLinuxUtils";
    private const string LogPath = "/var/lib/dotnet-linux-utils-remote/install.log";
    private const string ForwardingPath = "/etc/sysctl.d/99-dotnet-linux-utils-remote.conf";
    private const string Packages = "https://pkgs.tailscale.com/stable";
    private static readonly string[] Everything = ["0.0.0.0/0", "::/0"];

    public async Task<RemoteStatus> GetAsync(CancellationToken cancellationToken = default)
    {
        if ((await runner.RunAsync("systemctl", ["is-active", $"{UnitName}.service"], cancellationToken: cancellationToken)).StandardOutput.Trim() is "active" or "activating")
            return new RemoteStatus(RemoteState.Installing, Output: ReadLog());
        var result = await runner.RunAsync("tailscale", ["status", "--json"], cancellationToken: cancellationToken);
        if (result.ExitCode == BashExecutor.NotStartedExitCode)
            // An installation that worked leaves no log.
            return new RemoteStatus(RemoteState.NotInstalled, Problem: File.Exists(LogPath) ? "Installing Tailscale failed. What it said is below." : null, Output: ReadLog());
        if (!result.Success)
            return new RemoteStatus(RemoteState.Off, Problem: "Tailscale doesn't run. See why with: services log tailscaled");
        var prefs = await runner.RunAsync("tailscale", ["debug", "prefs"], cancellationToken: cancellationToken);
        return Parse(result.StandardOutput, prefs.Success ? prefs.StandardOutput : "{}", FindHomeNetwork());
    }

    /// <summary>Parses the answers of "tailscale status --json" and "tailscale debug prefs".</summary>
    public static RemoteStatus Parse(string status, string prefs, string? homeNetwork)
    {
        var json = JsonNode.Parse(status)!;
        var self = json["Self"];
        var state = (string?)json["BackendState"] switch
        {
            "Running" => RemoteState.Connected,
            "Starting" => RemoteState.Connecting,
            "Stopped" => RemoteState.Off,
            // Waits for the owner, if new devices need approval.
            "NeedsMachineAuth" => RemoteState.Connecting,
            _ => RemoteState.NeedsLogin
        };
        string url = (string?)json["AuthURL"] ?? "";
        string[] wanted = Texts(JsonNode.Parse(prefs)?["AdvertiseRoutes"]), allowed = Texts(self?["AllowedIPs"]);
        bool home = homeNetwork is not null && wanted.Contains(homeNetwork), exit = wanted.Contains(Everything[0]);
        return new RemoteStatus(state, url.StartsWith("https://") || url.StartsWith("http://") ? url : null, ((string?)self?["DNSName"] ?? "").TrimEnd('.'),
            Texts(json["TailscaleIPs"]), (string?)json["CurrentTailnet"]?["Name"] ?? "", (DateTimeOffset?)self?["KeyExpiry"], homeNetwork, home, exit,
            state == RemoteState.Connected && wanted.Any(w => !allowed.Contains(w)),
            (json["Peer"] as JsonObject ?? []).Select(p => p.Value!).Where(p => (string?)p["DNSName"] is { Length: > 0 }).Select(p =>
            {
                bool online = (bool?)p["Online"] ?? false;
                var seen = (DateTimeOffset?)p["LastSeen"];
                return new RemoteDevice(((string)p["DNSName"]!).Split('.')[0], Texts(p["TailscaleIPs"]).FirstOrDefault() ?? "", (string?)p["OS"] ?? "",
                    online, online || seen is null || seen.Value.Year < 2000 ? null : seen);
            }).OrderByDescending(p => p.Online).ThenBy(p => p.Name).ToList(),
            state == RemoteState.Connected && Texts(json["Health"]) is [var first, ..] ? first : null);

        static string[] Texts(JsonNode? list) => (list as JsonArray ?? []).Select(t => (string?)t ?? "").Where(t => t != "").ToArray();
    }

    /// <summary>For <see cref="HealthReader"/>. Returns null if this machine doesn't use it.</summary>
    public async Task<HealthCheck?> CheckAsync(CancellationToken cancellationToken = default)
    {
        if (!File.Exists("/usr/bin/tailscale"))
            return null;
        var result = await runner.RunAsync("tailscale", ["status", "--json"], cancellationToken: cancellationToken);
        if (!result.Success)
            return new HealthCheck(HealthLevel.Warning, "Remote access", "Tailscale doesn't run", "See why with: services log tailscaled");
        var status = Parse(result.StandardOutput, "{}", null);
        const string advice = "Do that on the Remote access page. To never have to, turn off key expiry for this machine on Tailscale's own page.";
        return status switch
        {
            // It had a name before, so it was in the network.
            { State: RemoteState.NeedsLogin, LoginEnds: not null } => new HealthCheck(HealthLevel.Warning, "Remote access", "This machine has to log in to Tailscale again", advice),
            { State: RemoteState.Connected, LoginEnds: { } ends } when ends - DateTimeOffset.Now < TimeSpan.FromDays(14) =>
                new HealthCheck(HealthLevel.Warning, "Remote access", $"Ends in {HealthReader.FormatDuration(ends - DateTimeOffset.Now)}, unless this machine logs in to Tailscale again", advice),
            { State: RemoteState.Connected } => new HealthCheck(HealthLevel.Ok, "Remote access", $"Connected as {status.Name}"),
            _ => null
        };
    }

    /// <summary>Starts installing Tailscale in the background.</summary>
    public async Task StartInstallAsync(CancellationToken cancellationToken = default)
    {
        if ((await GetAsync(cancellationToken)).State != RemoteState.NotInstalled)
            throw new InvalidOperationException("Tailscale is installed already, or is being installed.");
        (await runner.RunAsync("systemd-run", ["--quiet", "--collect", $"--unit={UnitName}", "--setenv=HOME=/root", Program, "run-remote-install"], cancellationToken: cancellationToken))
            .EnsureSuccess("Starting the installation");
    }

    /// <summary>Installs Tailscale from its makers' own package source, so that it is updated with everything else. systemd runs it.</summary>
    public async Task InstallAsync(CancellationToken cancellationToken = default)
    {
        RootFile.MakeFolder(Path.GetDirectoryName(LogPath)!);
        RootFile.Write(LogPath, "Adding the package source of Tailscale\n");
        try
        {
            var source = new PackageSource(runner, LogPath);
            var (id, codename) = await PackageSource.GetSystemAsync(cancellationToken);
            await source.InstallAsync("tailscale", $"{Packages}/{id}/{codename}.noarmor.gpg", $"{Packages}/{id} {codename} main", ["tailscale"], cancellationToken);
            await source.RunAsync(["systemctl", "enable", "--now", "tailscaled"], cancellationToken);
        }
        catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException or IOException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            await File.AppendAllTextAsync(LogPath, $"Failed: {ex.Message}\n", CancellationToken.None);
            throw;
        }
        File.Delete(LogPath);
    }

    /// <summary>Connects. If this machine has to log in, <see cref="RemoteStatus.LoginUrl"/> says where afterwards.</summary>
    public async Task ConnectAsync(CancellationToken cancellationToken = default)
    {
        // Otherwise, it takes over how this machine looks up names, and services here would depend on it.
        (await runner.RunAsync("tailscale", ["set", "--accept-dns=false"], cancellationToken: cancellationToken)).EnsureSuccess("Setting up Tailscale");
        // Without options, because it then keeps those that are set. It would wait until somebody has logged in, but
        // Tailscale itself remembers that it is waiting for that.
        var result = await runner.RunAsync("tailscale", ["up"], TimeSpan.FromSeconds(12), cancellationToken);
        if (!result.Success && !result.TimedOut)
            result.EnsureSuccess("Connecting");
        if (result.TimedOut && (await GetAsync(cancellationToken)) is { State: RemoteState.NeedsLogin, LoginUrl: null })
            throw new InvalidOperationException("Tailscale can't be reached. Check that this machine has internet, and try again.");
    }

    /// <summary>Ends the connection, until <see cref="ConnectAsync"/>.</summary>
    public async Task DisconnectAsync(CancellationToken cancellationToken = default) =>
        (await runner.RunAsync("tailscale", ["down", "--accept-risk=all"], cancellationToken: cancellationToken)).EnsureSuccess("Disconnecting");

    /// <summary>Takes this machine out of the network.</summary>
    public async Task LogOutAsync(CancellationToken cancellationToken = default) =>
        (await runner.RunAsync("tailscale", ["logout"], cancellationToken: cancellationToken)).EnsureSuccess("Logging out");

    /// <summary>Chooses what the other devices can use through this machine.</summary>
    public async Task ShareAsync(bool home, bool exitNode, CancellationToken cancellationToken = default)
    {
        string? network = FindHomeNetwork();
        if (home && network is null)
            throw new InvalidOperationException("This machine isn't in a network that could be shared.");
        if (home || exitNode)
        {
            await File.WriteAllTextAsync(ForwardingPath, "# Lets this machine pass on traffic for remote access. Written by dotnet-linux-utils.\nnet.ipv4.ip_forward = 1\n# With a dash, because not every machine has IPv6.\n-net.ipv6.conf.all.forwarding = 1\n", cancellationToken);
            (await runner.RunAsync("sysctl", ["-e", "-q", "-p", ForwardingPath], cancellationToken: cancellationToken)).EnsureSuccess("Letting traffic through");
        }
        else
        {
            // Stays on until the next restart, because the router may need it too.
            File.Delete(ForwardingPath);
        }
        (await runner.RunAsync("tailscale", ["set", $"--advertise-routes={(home ? network : "")}", $"--advertise-exit-node={(exitNode ? "true" : "false")}"], cancellationToken: cancellationToken))
            .EnsureSuccess("Changing what is shared");
    }

    /// <summary>Returns the network that this machine reaches the internet through, such as "10.0.0.0/24".</summary>
    private static string? FindHomeNetwork() => NetworkInterface.GetAllNetworkInterfaces()
        .Where(i => i.OperationalStatus == OperationalStatus.Up).Select(i => i.GetIPProperties())
        .Where(p => p.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any)))
        .SelectMany(p => p.UnicastAddresses).Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork && a.PrefixLength is >= 16 and <= 30 && LoginBlocker.IsLocal(a.Address))
        .Select(a =>
        {
            uint address = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(a.Address.GetAddressBytes()) & uint.MaxValue << 32 - a.PrefixLength;
            byte[] bytes = new byte[4];
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(bytes, address);
            return $"{new IPAddress(bytes)}/{a.PrefixLength}";
        }).FirstOrDefault();

    private static string? ReadLog() => File.Exists(LogPath) ? string.Join('\n', File.ReadLines(LogPath).TakeLast(20)) : null;
}
