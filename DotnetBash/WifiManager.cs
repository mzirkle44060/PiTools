using System.Text;

namespace DotnetBash;

public sealed record StoredConnection(bool Active, string Name);

/// <param name="Security">Such as "WPA2", or empty for an open network.</param>
/// <param name="StoredId">Identifies the stored connection for this network, or null if it isn't stored.</param>
/// <param name="InRange">False for a stored network that isn't in range. Then only its name is known.</param>
public sealed record WifiNetwork(
    string Ssid, int Percent, string Frequency, string Security, bool Connected, string? StoredId, bool InRange = true);

public sealed record WifiSignal(string Ssid, int Percent, string Rate, string Frequency);

/// <summary>Manages network connections through NetworkManager (nmcli).</summary>
public sealed class WifiManager(ICommandRunner runner)
{
    // Well under the time for confirming, so that a slow connection still leaves time to confirm.
    private const string ConnectSeconds = "45";

    // NetworkManager's values: 2 is off, 3 is on. The last file by name wins, hence "zz".
    private const string PowerSavingPath = "/etc/NetworkManager/conf.d/zz-dotnet-linux-utils-powersave.conf";
    private const string ProfileFolder = "/etc/NetworkManager/system-connections";

    private readonly NetworkUndo _undo = new(runner);

    /// <param name="Active">Whether it is connected. False while it is still trying.</param>
    private sealed record Profile(string Uuid, bool IsWifi, bool Active, string Name);

    public async Task<IReadOnlyList<StoredConnection>> GetConnectionsAsync(CancellationToken cancellationToken = default)
    {
        var result = await RunAsync("Listing networks", "sudo",
            ["nmcli", "-t", "-f", "ACTIVE,NAME", "con"], cancellationToken);
        return ParseConnections(result.StandardOutput);
    }

    /// <summary>Rescans and returns nmcli's table of visible networks.</summary>
    public async Task<string> ScanAsync(CancellationToken cancellationToken = default)
    {
        var result = await RunAsync("Scanning for networks", "nmcli",
            ["device", "wifi", "list", "--rescan", "yes"], cancellationToken);
        return result.StandardOutput;
    }

    /// <summary>Connects to a stored network. See <see cref="SwitchAsync"/> for the result.</summary>
    public async Task<string?> ConnectAsync(string name, CancellationToken cancellationToken = default)
    {
        var target = (await GetProfilesAsync(cancellationToken)).FirstOrDefault(p => p.Name == name);
        // Bringing up a wired connection leaves the Wi-Fi alone.
        bool replacesWifi = target is null || target.IsWifi;
        return await SwitchAsync(name, target?.Uuid, replacesWifi,
            ["nmcli", "--wait", ConnectSeconds, "con", "up", name], cancellationToken);
    }

    /// <summary>Connects to a stored Wi-Fi network by <see cref="WifiNetwork.StoredId"/>. See <see cref="SwitchAsync"/>.</summary>
    public async Task<string?> ConnectStoredAsync(string storedId, CancellationToken cancellationToken = default)
    {
        var target = (await GetProfilesAsync(cancellationToken)).FirstOrDefault(p => p.IsWifi && p.Uuid == storedId)
            ?? throw new ArgumentException("That network isn't stored any more.");
        return await SwitchAsync(target.Name, target.Uuid, replacesWifi: true,
            ["nmcli", "--wait", ConnectSeconds, "con", "up", "uuid", target.Uuid], cancellationToken);
    }

    /// <summary>
    /// Returns the networks in range, the connected one first and then the strongest, followed by other stored networks.
    /// </summary>
    public async Task<IReadOnlyList<WifiNetwork>> GetNetworksAsync(CancellationToken cancellationToken = default)
    {
        // Scans again only if the last scan is more than half a minute old.
        var result = await RunAsync("Looking for networks", "sudo",
            ["nmcli", "-t", "-f", "ACTIVE,SSID,SIGNAL,FREQ,SECURITY", "device", "wifi", "list", "--rescan", "auto"],
            cancellationToken);
        var stored = await GetStoredNetworksAsync(cancellationToken);

        var inRange = result.StandardOutput.Split('\n')
            .Select(SplitFields)
            // Hidden networks have no name.
            .Where(f => f.Count == 5 && f[1].Length > 0)
            // One network can have several access points.
            .GroupBy(f => f[1])
            .Select(points =>
            {
                var best = points.OrderByDescending(f => f[0] == "yes").ThenByDescending(f => ParsePercent(f[2])).First();
                bool connected = best[0] == "yes";
                var profiles = stored[best[1]];
                string? storedId = (profiles.FirstOrDefault(p => p.Active) ?? profiles.FirstOrDefault())?.Uuid;
                return new WifiNetwork(best[1], ParsePercent(best[2]), best[3], best[4], connected, storedId);
            })
            .OrderByDescending(n => n.Connected).ThenByDescending(n => n.Percent)
            .ToList();
        var others = stored.Where(s => inRange.All(n => n.Ssid != s.Key)).OrderBy(s => s.Key)
            .Select(s => new WifiNetwork(s.Key, 0, "", "", s.Any(p => p.Active), s.First().Uuid, InRange: false));
        return [.. inRange, .. others];
    }

    public Task DisconnectAsync(string name, CancellationToken cancellationToken = default) =>
        RunAsync($"Disconnecting from {name}", "sudo", ["nmcli", "con", "down", name], cancellationToken);

    /// <summary>
    /// Joins a network and stores it. Leave the password empty for an open network. See <see cref="SwitchAsync"/> for
    /// the result.
    /// </summary>
    public async Task<string?> ConnectNewAsync(string ssid, string password, CancellationToken cancellationToken = default)
    {
        if (ssid.Any(char.IsControl) || Encoding.UTF8.GetByteCount(ssid) is 0 or > 32)
            throw new ArgumentException("A network name has 1 to 32 characters.");
        if (password.Any(c => c is < ' ' or > '~') || (password.Length is not 0 and not (>= 8 and <= 64)))
            throw new ArgumentException("A Wi-Fi password has 8 to 63 characters, without accents or symbols from other alphabets.");
        await _undo.ThrowIfWaitingAsync(cancellationToken);

        var network = (await GetNetworksAsync(cancellationToken)).FirstOrDefault(n => n.Ssid == ssid);
        if (network is { Security: string security } && security.Contains("802.1X"))
            throw new ArgumentException($"{ssid} needs a user name as well as a password, which isn't supported here.");
        // Replaced below if this works, such as after the network got a new password.
        var replaced = (await GetStoredNetworksAsync(cancellationToken))[ssid].Where(p => !p.Active).ToList();
        bool onlyWpa3 = network is not null && network.Security.Split(' ') is var kinds
            && kinds.Contains("WPA3") && !kinds.Contains("WPA2") && !kinds.Contains("WPA1");

        // Written as a file rather than given to nmcli as an argument, because sudo writes arguments to the system log.
        string uuid = Guid.NewGuid().ToString();
        string path = $"{ProfileFolder}/{uuid}.nmconnection";
        var saved = await runner.RunAsync("sudo", ["install", "-m", "600", "/dev/stdin", path],
            cancellationToken: cancellationToken, standardInput: FormatProfile(uuid, ssid, password, onlyWpa3));
        saved.EnsureSuccess("Saving the network");

        string? previous;
        try
        {
            await RunAsync("Saving the network", "sudo", ["nmcli", "con", "load", path], cancellationToken);
            previous = await SwitchAsync(ssid, uuid, replacesWifi: true,
                ["nmcli", "--wait", ConnectSeconds, "con", "up", "uuid", uuid], cancellationToken);
        }
        catch
        {
            // Don't keep a network that didn't work, such as one with a mistyped password.
            await runner.RunAsync("sudo", ["nmcli", "con", "delete", "uuid", uuid], cancellationToken: CancellationToken.None);
            await runner.RunAsync("sudo", ["rm", "-f", path], cancellationToken: CancellationToken.None);
            throw;
        }
        foreach (var old in replaced)
            await runner.RunAsync("sudo", ["nmcli", "con", "delete", "uuid", old.Uuid], cancellationToken: cancellationToken);
        return previous;
    }

    /// <summary>Returns the current network's signal, or null if Wi-Fi isn't connected.</summary>
    public async Task<WifiSignal?> GetSignalAsync(CancellationToken cancellationToken = default)
    {
        var result = await RunAsync("Reading the signal", "nmcli",
            ["-t", "-f", "ACTIVE,SSID,SIGNAL,RATE,FREQ", "device", "wifi", "list", "--rescan", "no"], cancellationToken);
        return result.StandardOutput.Split('\n')
            .Select(SplitFields)
            .Where(f => f.Count == 5 && f[0] == "yes")
            .Select(f => new WifiSignal(f[1], int.TryParse(f[2], out int percent) ? percent : 0, f[3], f[4]))
            .FirstOrDefault();
    }

    /// <summary>
    /// Returns the power saving setting that was saved, which counts from the next connection. If none was, returns
    /// what the adapter does now, or null if there is no Wi-Fi adapter.
    /// </summary>
    public async Task<bool?> GetPowerSavingSettingAsync(CancellationToken cancellationToken = default)
    {
        if (await GetPowerSavingAsync(cancellationToken) is not bool now)
            return null;
        string saved = File.Exists(PowerSavingPath) ? await File.ReadAllTextAsync(PowerSavingPath, cancellationToken) : "";
        return saved.Contains("powersave = 3") || (!saved.Contains("powersave = 2") && now);
    }

    /// <summary>Forgets a network by its name in the air. Refuses for the one that is connected.</summary>
    public async Task ForgetNetworkAsync(string ssid, CancellationToken cancellationToken = default)
    {
        var profiles = (await GetStoredNetworksAsync(cancellationToken))[ssid].ToList();
        if (profiles.Count == 0)
            throw new ArgumentException("That network isn't stored any more.");
        if (profiles.Any(p => p.Active))
            throw new InvalidOperationException("This machine is connected to that network. Switch to another one first.");
        await _undo.ThrowIfWaitingAsync(cancellationToken);
        foreach (var profile in profiles)
            await RunAsync($"Forgetting {ssid}", "sudo", ["nmcli", "con", "delete", "uuid", profile.Uuid], cancellationToken);
    }

    /// <summary>Returns whether Wi-Fi power saving is on, or null if there is no Wi-Fi adapter.</summary>
    public async Task<bool?> GetPowerSavingAsync(CancellationToken cancellationToken = default)
    {
        if (await GetAdapterAsync(cancellationToken) is not string adapter)
            return null;

        // Full path: ordinary users don't have /usr/sbin on their PATH.
        var result = await RunAsync("Reading the power saving setting", "/usr/sbin/iw",
            ["dev", adapter, "get", "power_save"], cancellationToken);
        return result.StandardOutput.Trim().EndsWith("on");
    }

    /// <summary>
    /// Turns power saving on or off, now and after restarts. Returns false if it was saved but can't take effect
    /// until Wi-Fi next connects.
    /// </summary>
    public async Task<bool> SetPowerSavingAsync(bool on, CancellationToken cancellationToken = default)
    {
        const string script = """
            printf '[connection]\nwifi.powersave = %s\n' "$1" |
                sudo tee "$2" >/dev/null &&
                sudo nmcli general reload conf
            """;
        var saved = await runner.RunScriptAsync(script, [on ? "3" : "2", PowerSavingPath], cancellationToken: cancellationToken);
        saved.EnsureSuccess("Saving the power saving setting");

        if (await GetAdapterAsync(cancellationToken) is not string adapter)
            return false;
        var applied = await runner.RunAsync("sudo", ["iw", "dev", adapter, "set", "power_save", on ? "on" : "off"],
            cancellationToken: cancellationToken);
        return applied.Success;
    }

    /// <summary>Returns NetworkManager's file for a network.</summary>
    internal static string FormatProfile(string uuid, string ssid, string password, bool onlyWpa3)
    {
        static string Escape(string value) => value.Replace("\\", "\\\\").Replace(" ", "\\s");

        // The name as bytes, which leaves nothing in it to escape.
        string name = string.Concat(Encoding.UTF8.GetBytes(ssid).Select(b => $"{b};"));
        string security = password.Length == 0 ? "" : $"""

            [wifi-security]
            key-mgmt={(onlyWpa3 ? "sae" : "wpa-psk")}
            psk={Escape(password)}

            """;
        return $"""
            [connection]
            id={Escape(ssid)}
            uuid={uuid}
            type=wifi

            [wifi]
            mode=infrastructure
            ssid={name}
            {security}
            [ipv4]
            method=auto

            [ipv6]
            method=auto

            """.ReplaceLineEndings("\n");
    }

    public Task ForgetAsync(string name, CancellationToken cancellationToken = default) =>
        RunAsync($"Forgetting {name}", "sudo", ["nmcli", "connection", "delete", name], cancellationToken);

    /// <summary>Parses "yes:name" lines from nmcli's terse output, where ':' and '\' in a name are escaped.</summary>
    public static IReadOnlyList<StoredConnection> ParseConnections(string output)
    {
        var connections = new List<StoredConnection>();
        foreach (string line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var fields = SplitFields(line);
            if (fields.Count >= 2)
                connections.Add(new StoredConnection(fields[0] == "yes", string.Join(':', fields.Skip(1))));
        }
        return connections;
    }

    /// <summary>
    /// Switches network without the risk of losing a machine that is only reachable over Wi-Fi: unless
    /// it is kept in time (see <see cref="NetworkUndo"/>), the previous network comes back.
    /// Returns the previous network's name, or null if there was none to go back to.
    /// </summary>
    private async Task<string?> SwitchAsync(
        string name, string? uuid, bool replacesWifi, string[] command, CancellationToken cancellationToken)
    {
        await _undo.ThrowIfWaitingAsync(cancellationToken);

        var previous = (await GetProfilesAsync(cancellationToken)).FirstOrDefault(p => p.Active && p.IsWifi);
        if (previous is null || previous.Uuid == uuid || !replacesWifi)
        {
            await RunAsync($"Connecting to {name}", "sudo", command, cancellationToken);
            return null;
        }

        await _undo.ScheduleAsync($"Wi-Fi goes back to {previous.Name}",
            undo: [["nmcli", "con", "up", "uuid", previous.Uuid]], keep: [], cancellationToken);
        var result = await runner.RunAsync("sudo", command, cancellationToken: cancellationToken);
        if (!result.Success)
        {
            await _undo.UndoNowAsync(CancellationToken.None);
            result.EnsureSuccess($"Connecting to {name}");
        }
        return previous.Name;
    }

    private static int ParsePercent(string value) => int.TryParse(value, out int percent) ? percent : 0;

    /// <summary>Returns the stored Wi-Fi networks by SSID, which can differ from the stored connection's name.</summary>
    private async Task<ILookup<string, Profile>> GetStoredNetworksAsync(CancellationToken cancellationToken)
    {
        var stored = new List<(string Ssid, Profile Profile)>();
        foreach (var profile in (await GetProfilesAsync(cancellationToken)).Where(p => p.IsWifi))
        {
            var result = await runner.RunAsync("sudo",
                ["nmcli", "-t", "-f", "802-11-wireless.ssid,802-11-wireless.mode", "con", "show", "uuid", profile.Uuid],
                cancellationToken: cancellationToken);
            var values = result.StandardOutput.Split('\n').Select(line => line.Split(':', 2)).Where(v => v.Length == 2)
                .ToDictionary(v => v[0], v => v[1]);
            // Skips networks that this machine offers itself.
            if (values.GetValueOrDefault("802-11-wireless.mode") != "ap"
                && values.GetValueOrDefault("802-11-wireless.ssid") is string ssid)
                stored.Add((ssid, profile));
        }
        return stored.ToLookup(s => s.Ssid, s => s.Profile);
    }

    private async Task<IReadOnlyList<Profile>> GetProfilesAsync(CancellationToken cancellationToken)
    {
        var result = await RunAsync("Listing networks", "sudo",
            ["nmcli", "-t", "-f", "UUID,TYPE,STATE,NAME", "con"], cancellationToken);
        return result.StandardOutput.Split('\n')
            .Select(SplitFields)
            .Where(f => f.Count == 4)
            .Select(f => new Profile(f[0], f[1] == "802-11-wireless", f[2] == "activated", f[3]))
            .ToList();
    }

    private async Task<string?> GetAdapterAsync(CancellationToken cancellationToken)
    {
        var result = await RunAsync("Finding the Wi-Fi adapter", "nmcli",
            ["-t", "-f", "DEVICE,TYPE", "device"], cancellationToken);
        return result.StandardOutput.Split('\n').Select(SplitFields)
            .FirstOrDefault(f => f.Count == 2 && f[1] == "wifi")?[0];
    }

    /// <summary>Splits a line of nmcli's terse output at each ':', where ':' and '\' in a value are escaped.</summary>
    private static List<string> SplitFields(string line)
    {
        var fields = new List<string>();
        var field = new StringBuilder();
        for (int i = 0; i < line.Length; i++)
        {
            if (line[i] == ':')
            {
                fields.Add(field.ToString());
                field.Clear();
                continue;
            }
            if (line[i] == '\\' && i + 1 < line.Length)
                i++;
            field.Append(line[i]);
        }
        fields.Add(field.ToString());
        return fields;
    }

    private async Task<CommandResult> RunAsync(
        string action, string fileName, string[] arguments, CancellationToken cancellationToken)
    {
        var result = await runner.RunAsync(fileName, arguments, cancellationToken: cancellationToken);
        return result.EnsureSuccess(action);
    }
}
