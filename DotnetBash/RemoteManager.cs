using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace DotnetBash;

public enum RemoteState { NotInstalled, Installing, NeedsLogin, Off, Connecting, Connected }

/// <summary>Another device in the same private network.</summary>
/// <param name="LastSeen">When it was last there, or null if it is there now or nobody knows.</param>
public sealed record RemoteDevice(string Name, string Address, string System, bool Online, DateTimeOffset? LastSeen);

/// <param name="LoginUrl">Where somebody has to log in to add this machine, or null.</param>
/// <param name="LoginQr">The same as a picture for a phone's camera, as an address of an image, or null.</param>
/// <param name="Name">This machine's full name in the network.</param>
/// <param name="Account">Who the network belongs to.</param>
/// <param name="LoginEnds">When this machine has to log in again, or null if never.</param>
/// <param name="HomeNetwork">This machine's own network, such as "10.0.0.0/24", or null.</param>
/// <param name="SharesHome">Whether the other devices can reach that network through this machine.</param>
/// <param name="ExitNode">Whether they can use this machine's internet connection.</param>
/// <param name="HomeWaits">Whether <paramref name="SharesHome"/> waits for the owner's approval, and <paramref name="ExitWaits"/> the same for the other.</param>
/// <param name="NeedsApproval">Whether one of these two waits until the owner allows it on Tailscale's page.</param>
/// <param name="Problem">What Tailscale or the installation complains about, or null.</param>
/// <param name="Output">The end of what the installation said, if it runs or failed.</param>
public sealed record RemoteStatus(
    RemoteState State, string? LoginUrl = null, string Name = "", IReadOnlyList<string>? Addresses = null, string Account = "",
    DateTimeOffset? LoginEnds = null, string? HomeNetwork = null, bool SharesHome = false, bool ExitNode = false, bool NeedsApproval = false,
    IReadOnlyList<RemoteDevice>? Devices = null, string? Problem = null, string? Output = null, string? LoginQr = null,
    bool HomeWaits = false, bool ExitWaits = false);

/// <summary>What somebody chose before the set-up starts.</summary>
/// <param name="ShareHome">Whether the other devices can reach everything in this machine's network through it.</param>
/// <param name="ExitNode">Whether they can use its internet connection.</param>
/// <param name="Key">Lets this machine join without anybody logging in, or null.</param>
public sealed record RemotePlan(bool ShareHome, bool ExitNode, string? Key = null)
{
    // Keeps the key out of anything that prints this.
    public override string ToString() => nameof(RemotePlan);
}

/// <summary>
/// Makes this machine reachable from anywhere with Tailscale, which connects somebody's own devices in a private network,
/// without opening anything on the router at home. Changing needs to run as root.
/// </summary>
public sealed partial class RemoteManager(ICommandRunner runner)
{
    private const string UnitName = "pi-remote";
    private const string Program = "/opt/dotnet-linux-utils/DotnetLinuxUtils";
    private const string LogPath = "/var/lib/dotnet-linux-utils-remote/install.log";
    // With the key in it, so only root can read it, and it is deleted as soon as it was used.
    private const string PlanPath = "/var/lib/dotnet-linux-utils-remote/plan.json";
    private const string KeyPath = "/var/lib/dotnet-linux-utils-remote/key";
    // Tailscale only shows the picture once, so it is kept as long as the link counts. Gone after a restart, as the link is.
    private const string LoginPath = "/run/dotnet-linux-utils/remote-login.json";
    private const string ForwardingPath = "/etc/sysctl.d/99-dotnet-linux-utils-remote.conf";
    private const string Packages = "https://pkgs.tailscale.com/stable";
    private static readonly string[] Everything = ["0.0.0.0/0", "::/0"];

    /// <summary>The owner's list of machines, on Tailscale's own site.</summary>
    public const string MachinesPage = "https://login.tailscale.com/admin/machines";

    /// <summary>The same list, with only this machine in it.</summary>
    public static string PageOf(RemoteStatus status) => status.Name == "" ? MachinesPage : $"{MachinesPage}?q={Uri.EscapeDataString(status.Name.Split('.')[0])}";

    public async Task<RemoteStatus> GetAsync(CancellationToken cancellationToken = default)
    {
        if ((await runner.RunAsync("systemctl", ["is-active", $"{UnitName}.service"], cancellationToken: cancellationToken)).StandardOutput.Trim() is "active" or "activating")
            return new RemoteStatus(RemoteState.Installing, Output: ReadLog());
        var result = await runner.RunAsync("tailscale", ["status", "--json"], cancellationToken: cancellationToken);
        if (result.ExitCode == BashExecutor.NotStartedExitCode)
            // An installation that worked leaves no log.
            return new RemoteStatus(RemoteState.NotInstalled, HomeNetwork: FindHomeNetwork(), Problem: File.Exists(LogPath) ? "Setting up remote access failed. What it said is below." : null, Output: ReadLog());
        if (!result.Success)
            return new RemoteStatus(RemoteState.Off, Problem: "Tailscale doesn't run. See why with: services log tailscaled");
        var prefs = await runner.RunAsync("tailscale", ["debug", "prefs"], cancellationToken: cancellationToken);
        var status = Parse(result.StandardOutput, prefs.Success ? prefs.StandardOutput : "{}", FindHomeNetwork());
        if (status.State != RemoteState.NeedsLogin)
            return status;
        return status.LoginUrl is not null ? status with { LoginQr = ReadLoginQr(status.LoginUrl) }
            : File.Exists(LogPath) ? status with { Problem = "Setting up remote access failed. What it said is below.", Output = ReadLog() } : status;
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
            state == RemoteState.Connected && Texts(json["Health"]) is [var first, ..] ? first : null,
            HomeWaits: state == RemoteState.Connected && home && !allowed.Contains(homeNetwork), ExitWaits: state == RemoteState.Connected && exit && !allowed.Contains(Everything[0]));

        static string[] Texts(JsonNode? list) => (list as JsonArray ?? []).Select(t => (string?)t ?? "").Where(t => t != "").ToArray();
    }

    /// <summary>Returns the name that this machine has for devices in the same Tailscale network, or null if they can't reach it now.</summary>
    public async Task<string?> FindNameAsync(CancellationToken cancellationToken = default)
    {
        if (!File.Exists("/usr/bin/tailscale"))
            return null;
        var result = await runner.RunAsync("tailscale", ["status", "--json"], cancellationToken: cancellationToken);
        if (!result.Success)
            return null;
        var status = Parse(result.StandardOutput, "{}", null);
        return status.State != RemoteState.Connected ? null : status.Name != "" ? status.Name : status.Addresses?.FirstOrDefault();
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

    /// <summary>
    /// Starts everything up to the login in the background: installs Tailscale if it isn't there, and gets the link to log
    /// in with. With a key, the machine then joins by itself.
    /// </summary>
    public async Task StartSetupAsync(RemotePlan plan, CancellationToken cancellationToken = default)
    {
        plan = plan with { Key = string.IsNullOrWhiteSpace(plan.Key) ? null : plan.Key.Trim() };
        if (plan.Key is not null && !KeyShape().IsMatch(plan.Key))
            throw new ArgumentException("That isn't a key. It starts with tskey-auth-.");
        if (plan.ShareHome && FindHomeNetwork() is null)
            throw new InvalidOperationException("This machine isn't in a network that could be shared.");
        if ((await GetAsync(cancellationToken)).State is not (RemoteState.NotInstalled or RemoteState.NeedsLogin))
            throw new InvalidOperationException("Tailscale is set up already, or is being set up.");
        RootFile.Write(PlanPath, JsonSerializer.Serialize(plan));
        (await runner.RunAsync("systemd-run", ["--quiet", "--collect", $"--unit={UnitName}", "--setenv=HOME=/root", Program, "run-remote-setup"], cancellationToken: cancellationToken))
            .EnsureSuccess("Starting the installation");
    }

    /// <summary>Does what <see cref="StartSetupAsync"/> started. systemd runs it.</summary>
    public async Task SetUpAsync(CancellationToken cancellationToken = default)
    {
        RootFile.MakeFolder(Path.GetDirectoryName(LogPath)!);
        RootFile.Write(LogPath, "");
        try
        {
            var plan = JsonSerializer.Deserialize<RemotePlan>(File.ReadAllText(PlanPath)) ?? new RemotePlan(false, false);
            File.Delete(PlanPath);
            await InstallAsync(cancellationToken);
            await File.AppendAllTextAsync(LogPath, plan.Key is null ? "Asking Tailscale for the link to log in with\n" : "Joining with the key\n", cancellationToken);
            await LogInAsync(plan, cancellationToken);
        }
        catch (Exception ex) when (ex is InvalidOperationException or CommandFailedException or HttpRequestException or IOException or JsonException
            or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            await File.AppendAllTextAsync(LogPath, $"Failed: {ex.Message}\n", CancellationToken.None);
            throw;
        }
        finally
        {
            File.Delete(PlanPath);
        }
        // One that worked leaves no log.
        File.Delete(LogPath);
    }

    /// <summary>Installs Tailscale from its makers' own package source, so that it is updated with everything else.</summary>
    public async Task InstallAsync(CancellationToken cancellationToken = default)
    {
        if (File.Exists("/usr/bin/tailscale"))
            return;
        RootFile.MakeFolder(Path.GetDirectoryName(LogPath)!);
        await File.AppendAllTextAsync(LogPath, "Adding the package source of Tailscale\n", cancellationToken);
        var source = new PackageSource(runner, LogPath);
        var (id, codename) = await PackageSource.GetSystemAsync(cancellationToken);
        await source.InstallAsync("tailscale", $"{Packages}/{id}/{codename}.noarmor.gpg", $"{Packages}/{id} {codename} main", ["tailscale"], cancellationToken);
        await source.RunAsync(["systemctl", "enable", "--now", "tailscaled"], cancellationToken);
    }

    /// <summary>
    /// Connects again after <see cref="DisconnectAsync"/>. If this machine has to log in, <see cref="RemoteStatus.LoginUrl"/>
    /// says where afterwards.
    /// </summary>
    public async Task ConnectAsync(CancellationToken cancellationToken = default)
    {
        var status = await GetAsync(cancellationToken);
        if (status.State == RemoteState.NeedsLogin)
        {
            await LogInAsync(new RemotePlan(status.SharesHome, status.ExitNode), cancellationToken);
            return;
        }
        // Without options, because it then keeps those that are set.
        var result = await runner.RunAsync("tailscale", ["up"], TimeSpan.FromSeconds(12), cancellationToken);
        if (!result.TimedOut)
            result.EnsureSuccess("Connecting");
    }

    /// <summary>What "tailscale up" and "tailscale set" need to know. Also lets traffic through, if something is shared.</summary>
    public async Task<string[]> PrepareAsync(bool home, bool exitNode, CancellationToken cancellationToken = default)
    {
        string? network = FindHomeNetwork();
        if (home && network is null)
            throw new InvalidOperationException("This machine isn't in a network that could be shared.");
        if (home || exitNode)
        {
            await File.WriteAllTextAsync(ForwardingPath, "# Lets this machine pass on traffic for remote access. Written by dotnet-linux-utils.\nnet.ipv4.ip_forward = 1\n# With a dash, because not every machine has IPv6.\n-net.ipv6.conf.all.forwarding = 1\n" + ListenToRouters(), cancellationToken);
            (await runner.RunAsync("sysctl", ["-e", "-q", "-p", ForwardingPath], cancellationToken: cancellationToken)).EnsureSuccess("Letting traffic through");
        }
        else
        {
            // Stays on until the next restart, because the router may need it too.
            File.Delete(ForwardingPath);
        }
        return
        [
            // Otherwise, it takes over how this machine looks up names, and services here would depend on it.
            "--accept-dns=false", $"--advertise-routes={(home ? network : "")}", $"--advertise-exit-node={(exitNode ? "true" : "false")}"
        ];
    }

    /// <summary>
    /// A machine that passes on IPv6 traffic takes itself for a router, and no longer listens to the real one. It then loses
    /// its own IPv6 connection to the internet after a while. 2 means to listen all the same.
    /// </summary>
    private static string ListenToRouters()
    {
        const string settings = "/proc/sys/net/ipv6/conf";
        if (!Directory.Exists(settings))
            return "";
        // Where it is 0, something else listens, such as NetworkManager, and would be disturbed by this.
        return string.Concat(Directory.GetDirectories(settings).Select(d => Path.GetFileName(d)!)
            .Where(i => i is not ("all" or "default" or "lo") && !i.StartsWith("tailscale", StringComparison.Ordinal)
                && !i.StartsWith("veth", StringComparison.Ordinal) && !i.StartsWith("br-", StringComparison.Ordinal) && !i.StartsWith("docker", StringComparison.Ordinal)
                && File.ReadAllText($"{settings}/{i}/accept_ra").Trim() is ("1" or "2"))
            .Order(StringComparer.Ordinal)
            // A dot in the name of a port is written as a slash.
            .Select(i => $"-net.ipv6.conf.{i.Replace('.', '/')}.accept_ra = 2\n"));
    }

    private async Task LogInAsync(RemotePlan plan, CancellationToken cancellationToken)
    {
        string[] options = await PrepareAsync(plan.ShareHome, plan.ExitNode, cancellationToken);
        CommandResult result;
        try
        {
            // The first login only takes the options that come with it, and forgets any that were set before.
            List<string> command = ["up", "--json", .. options];
            if (plan.Key is not null)
            {
                // Not as an option, which everybody on this machine could read.
                RootFile.Write(KeyPath, plan.Key);
                command.Add($"--auth-key=file:{KeyPath}");
            }
            // Without a key, it would wait until somebody has logged in, but Tailscale remembers by itself that it waits for that.
            result = await runner.RunAsync("tailscale", command, TimeSpan.FromSeconds(plan.Key is null ? 12 : 60), cancellationToken);
            // Somebody chose other options by hand, which have to be repeated. This way, it at least connects.
            if (!result.Success && !result.TimedOut && plan.Key is null && result.StandardError.Contains("non-default", StringComparison.Ordinal))
            {
                result = await runner.RunAsync("tailscale", ["up"], TimeSpan.FromSeconds(12), cancellationToken);
                (await runner.RunAsync("tailscale", ["set", .. options], cancellationToken: cancellationToken)).EnsureSuccess("Setting up Tailscale");
            }
        }
        finally
        {
            File.Delete(KeyPath);
        }
        if (!result.TimedOut)
            result.EnsureSuccess("Connecting");
        else if (plan.Key is not null)
            throw new InvalidOperationException("Tailscale didn't answer. Check that this machine has internet, and try again.");
        else if (await GetAsync(cancellationToken) is { State: RemoteState.NeedsLogin, LoginUrl: null })
            throw new InvalidOperationException("Tailscale can't be reached. Check that this machine has internet, and try again.");

        if (LoginQr().Match(result.StandardOutput) is { Success: true } qr && LoginUrl().Match(result.StandardOutput) is { Success: true } url)
            RootFile.Write(LoginPath, JsonSerializer.Serialize(new[] { url.Groups[1].Value, qr.Groups[1].Value }));
    }

    private static string? ReadLoginQr(string url)
    {
        try
        {
            return File.Exists(LoginPath) && JsonSerializer.Deserialize<string[]>(File.ReadAllText(LoginPath)) is [var known, var picture] && known == url ? picture : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // Only root can read it, and the link is what matters.
            return null;
        }
    }

    /// <summary>Ends the connection, until <see cref="ConnectAsync"/>.</summary>
    public async Task DisconnectAsync(CancellationToken cancellationToken = default) =>
        (await runner.RunAsync("tailscale", ["down", "--accept-risk=all"], cancellationToken: cancellationToken)).EnsureSuccess("Disconnecting");

    /// <summary>Takes this machine out of the network.</summary>
    public async Task LogOutAsync(CancellationToken cancellationToken = default) =>
        (await runner.RunAsync("tailscale", ["logout"], cancellationToken: cancellationToken)).EnsureSuccess("Logging out");

    /// <summary>Chooses what the other devices can use through this machine.</summary>
    public async Task ShareAsync(bool home, bool exitNode, CancellationToken cancellationToken = default) =>
        (await runner.RunAsync("tailscale", ["set", .. await PrepareAsync(home, exitNode, cancellationToken)], cancellationToken: cancellationToken))
            .EnsureSuccess("Changing what is shared");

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

    [GeneratedRegex("^[A-Za-z0-9_-]{10,300}$")]
    private static partial Regex KeyShape();

    [GeneratedRegex("\"QR\": *\"(data:image/png;base64,[A-Za-z0-9+/=]+)\"")]
    private static partial Regex LoginQr();

    [GeneratedRegex("\"AuthURL\": *\"([^\"]+)\"")]
    private static partial Regex LoginUrl();
}
