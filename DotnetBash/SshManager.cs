using System.Globalization;
using System.Text.RegularExpressions;

namespace DotnetBash;

/// <summary>A key that may log in instead of a password.</summary>
/// <param name="Type">Such as "ED25519".</param>
/// <param name="Name">What its owner called it, usually a person and a machine.</param>
/// <param name="Fingerprint">Identifies it.</param>
public sealed record SshKey(string User, string Type, string Name, string Fingerprint);

/// <param name="Passwords">Whether a password is enough to log in.</param>
/// <param name="Root">Whether root can log in directly, at least with a key.</param>
/// <param name="Users">The people who can have a key.</param>
public sealed record SshStatus(int Port, bool Passwords, bool Root, IReadOnlyList<SshKey> Keys, IReadOnlyList<string> Users);

/// <summary>A login that worked.</summary>
/// <param name="With">Such as "publickey" or "password".</param>
public sealed record SshLogin(DateTimeOffset Time, string User, string Address, string With);

/// <summary>Failed logins from one address.</summary>
/// <param name="Names">The names that were tried, the most frequent first.</param>
public sealed record SshAttacker(string Address, int Count, IReadOnlyList<string> Names, DateTimeOffset Last);

public sealed record SshActivity(int Failed, IReadOnlyList<SshAttacker> Attackers, IReadOnlyList<SshLogin> Logins);

/// <summary>Reads and changes who can log in with SSH. Needs to run as root.</summary>
public sealed partial class SshManager(ICommandRunner runner)
{
    // sshd uses the first value that it finds, so this file has to come before the others there.
    private const string SettingsPath = "/etc/ssh/sshd_config.d/10-dotnet-linux-utils.conf";
    // Read by the file above. Gone after a restart, which undoes a change that nobody kept.
    private const string WaitingPath = "/run/dotnet-linux-utils/sshd-waiting.conf";
    private const string KeptPath = "/run/dotnet-linux-utils/sshd-kept";
    private const string Header = $"# Written by dotnet-linux-utils. Changes here are lost the next time it runs.\nInclude {WaitingPath}\n";

    private readonly NetworkUndo _undo = new(runner);

    /// <summary>Returns null if there is no SSH server.</summary>
    public async Task<SshStatus?> GetAsync(CancellationToken cancellationToken = default)
    {
        if (await ReadSettingsAsync(cancellationToken) is not { } settings)
            return null;
        return new SshStatus(Port(settings), settings.GetValueOrDefault("passwordauthentication") != "no" || settings.GetValueOrDefault("kbdinteractiveauthentication") == "yes",
            settings.GetValueOrDefault("permitrootlogin") != "no", await GetKeysAsync(cancellationToken),
            (await ReadAccountsAsync(cancellationToken)).Where(a => a.Id is >= 1000 and < 60000).Select(a => a.Name).ToList());
    }

    public async Task<int> GetPortAsync(CancellationToken cancellationToken = default) =>
        await ReadSettingsAsync(cancellationToken) is { } settings ? Port(settings) : 22;

    /// <summary>
    /// Changes who can log in. It undoes itself unless it is kept in time: see <see cref="NetworkUndo"/>. Nobody who is
    /// logged in is cut off.
    /// </summary>
    public async Task SetAsync(bool passwords, bool root, CancellationToken cancellationToken = default)
    {
        await _undo.ThrowIfWaitingAsync(cancellationToken);
        var status = await GetAsync(cancellationToken) ?? throw new InvalidOperationException("There is no SSH server on this machine.");
        if (!passwords && !(await GetAdminsAsync(cancellationToken)).Any(a => status.Keys.Any(k => k.User == a)))
            throw new InvalidOperationException("No admin has a key yet, so nobody could log in any more. Add your key first.");
        if (!File.Exists("/etc/ssh/sshd_config") || !IncludesFolder().IsMatch(await File.ReadAllTextAsync("/etc/ssh/sshd_config", cancellationToken)))
            throw new InvalidOperationException("/etc/ssh/sshd_config doesn't read the folder sshd_config.d, so this has to be changed there by hand.");

        string settings = $"PasswordAuthentication {(passwords ? "yes" : "no")}\nKbdInteractiveAuthentication no\nPermitRootLogin {(root ? "prohibit-password" : "no")}\n";
        RootFile.MakeFolder("/run/dotnet-linux-utils", everybodyReads: true);
        if (!File.Exists(SettingsPath))
            RootFile.Write(SettingsPath, Header);
        RootFile.Write(KeptPath, Header + settings);
        await _undo.ScheduleAsync("SSH goes back to its previous settings",
            undo: [["rm", "-f", WaitingPath], ["systemctl", "reload", "ssh"]],
            keep: [["install", "-m", "600", KeptPath, SettingsPath], ["rm", "-f", WaitingPath], ["systemctl", "reload", "ssh"]], cancellationToken);
        try
        {
            RootFile.Write(WaitingPath, settings);
            (await runner.RunAsync("sshd", ["-t"], cancellationToken: cancellationToken)).EnsureSuccess("Checking the SSH settings");
            (await runner.RunAsync("systemctl", ["reload", "ssh"], cancellationToken: cancellationToken)).EnsureSuccess("Applying the SSH settings");
            var now = await GetAsync(cancellationToken);
            if (now is null || now.Passwords != passwords || now.Root != root)
                throw new InvalidOperationException("Something else in the SSH settings overrides this. Look at the files in /etc/ssh/sshd_config.d.");
        }
        catch (Exception ex) when (ex is CommandFailedException or InvalidOperationException)
        {
            await _undo.UndoNowAsync(CancellationToken.None);
            throw;
        }
    }

    /// <summary>Returns who logged in, and who tried to, in the last days.</summary>
    public async Task<SshActivity> GetActivityAsync(int days, CancellationToken cancellationToken = default)
    {
        // The newer versions of SSH write as sshd-session. The limit is for machines that are attacked all the time.
        var result = await runner.RunAsync("journalctl", ["-t", "sshd", "-t", "sshd-session", "--since", $"-{days}d", "-n", "50000",
            "-o", "short-unix", "--no-pager", "-q"], TimeSpan.FromSeconds(60), cancellationToken);
        return ParseActivity(result.EnsureSuccess("Reading the logins").StandardOutput);
    }

    /// <summary>Parses the journal's lines, such as "1798618702.123456 pi sshd[12]: Failed password for root from 10.0.0.9 port 22 ssh2".</summary>
    public static SshActivity ParseActivity(string output)
    {
        var failures = new SshFailures();
        var failed = new List<(DateTimeOffset Time, string Name, string Address)>();
        var logins = new List<SshLogin>();
        foreach (string line in output.Split('\n'))
        {
            if (JournalLine().Match(line) is not { Success: true } parts)
                continue;
            var time = DateTimeOffset.FromUnixTimeSeconds(long.Parse(parts.Groups["time"].Value, CultureInfo.InvariantCulture)).ToLocalTime();
            if (AcceptedLine().Match(parts.Groups["message"].Value) is { Success: true } accepted)
                logins.Add(new SshLogin(time, accepted.Groups["user"].Value, accepted.Groups["address"].Value, accepted.Groups["with"].Value));
            else if (failures.Read(line) is var (name, address))
                failed.Add((time, name, address));
        }
        return new SshActivity(failed.Count,
            failed.GroupBy(f => f.Address).Select(g => new SshAttacker(g.Key, g.Count(),
                g.GroupBy(f => f.Name).OrderByDescending(n => n.Count()).Select(n => n.Key).Take(5).ToList(), g.Max(f => f.Time)))
                .OrderByDescending(a => a.Count).Take(50).ToList(),
            logins.OrderByDescending(l => l.Time).DistinctBy(l => (l.User, l.Address, l.With)).Take(20).ToList());
    }

    /// <summary>Finds failed logins in sshd's log, one line after the other.</summary>
    internal sealed class SshFailures
    {
        private readonly HashSet<string> _counted = [];

        /// <summary>Returns who failed to log in, if that is what a line of the journal says.</summary>
        /// <remarks>
        /// The name is whatever the attacker sent, even " from 1.2.3.4 port 5". So the address is read from the end of the line.
        /// </remarks>
        public (string Name, string Address)? Read(string line)
        {
            if (JournalLine().Match(line) is not { Success: true } parts || FailedLine().Match(parts.Groups["message"].Value) is not { Success: true } match)
                return null;
            string connection = parts.Groups["id"].Value;
            if (match.Groups["end"].Success)
            {
                // Its wrong passwords were counted one by one already.
                if (_counted.Remove(connection))
                    return null;
            }
            else
            {
                if (_counted.Count > 10_000)
                    _counted.Clear();
                _counted.Add(connection);
            }
            return (string.Concat(match.Groups["name"].Value.Take(40).Where(c => !char.IsControl(c))), match.Groups["address"].Value);
        }
    }

    /// <summary>Lets the owner of a key log in with it.</summary>
    /// <param name="text">The public key, as the device that it is from shows it.</param>
    /// <param name="name">What to call it, or empty for the name that comes with it.</param>
    /// <returns>The key.</returns>
    public async Task<SshKey> AddKeyAsync(string user, string text, string name, CancellationToken cancellationToken = default)
    {
        var account = await FindAccountAsync(user, cancellationToken);
        string line = await ReadPublicKeyAsync(text, name, cancellationToken);
        var key = await IdentifyAsync(user, line, cancellationToken) ?? throw NotAKey();
        if (key.Type == "DSA" || key.Type == "RSA" && key.Bits < 2048)
            throw new ArgumentException("That key is too weak, and SSH may refuse it. Make a new one of the type ED25519.");
        if ((await GetKeysAsync(cancellationToken)).Any(k => k.User == user && k.Fingerprint == key.Key.Fingerprint))
            throw new ArgumentException($"{user} has that key already.");

        // As that user and not as root, who could be led to another file through a link. sshd ignores files that others can change.
        const string script = """
            set -e; umask 077; mkdir -p "$1/.ssh"; f="$1/.ssh/authorized_keys"
            if [ -s "$f" ] && [ -n "$(tail -c 1 "$f")" ]; then echo >>"$f"; fi
            cat >>"$f"; chmod 700 "$1/.ssh"; chmod 600 "$f"
            """;
        await RunAsAsync(account, script, line + "\n", "Adding the key", cancellationToken);
        return key.Key;
    }

    /// <summary>Stops a key from working. Sessions that were opened with it stay open.</summary>
    public async Task RemoveKeyAsync(string user, string fingerprint, CancellationToken cancellationToken = default)
    {
        var account = await FindAccountAsync(user, cancellationToken);
        var status = await GetAsync(cancellationToken) ?? throw new InvalidOperationException("There is no SSH server on this machine.");
        if (!status.Keys.Any(k => k.User == user && k.Fingerprint == fingerprint))
            throw new ArgumentException("There is no such key.");
        var admins = await GetAdminsAsync(cancellationToken);
        if (!status.Passwords && !status.Keys.Any(k => admins.Contains(k.User) && !(k.User == user && k.Fingerprint == fingerprint)))
            throw new InvalidOperationException("This is the last key of an admin, and passwords don't work. Add another key first, or let passwords work.");

        string content = await RunAsAsync(account, "cat \"$1/.ssh/authorized_keys\"", null, "Reading the keys", cancellationToken);
        var kept = new List<string>();
        foreach (string line in content.TrimEnd('\n').Split('\n'))
        {
            // Comments and empty lines aren't keys, and stay.
            if ((await IdentifyAsync(user, line, cancellationToken))?.Key.Fingerprint != fingerprint)
                kept.Add(line);
        }
        await RunAsAsync(account, """
            set -e; umask 077; f="$1/.ssh/authorized_keys"; cat >"$f.new"; mv -f "$f.new" "$f"
            """, string.Concat(kept.Select(l => l + "\n")), "Removing the key", cancellationToken);
    }

    /// <summary>Returns a key as one line, whatever program it was copied from.</summary>
    private async Task<string> ReadPublicKeyAsync(string text, string name, CancellationToken cancellationToken)
    {
        text = text.Trim().ReplaceLineEndings("\n");
        if (text.Contains("PRIVATE KEY") || text.Contains("PuTTY-User-Key-File"))
            throw new ArgumentException("That is the private part of a key, which should never leave its device. Copy the public part, which starts with \"ssh-\".");
        if (text.StartsWith("---- BEGIN SSH2 PUBLIC KEY ----"))
        {
            // What PuTTYgen saves as a public key.
            if (name == "" && PuttyName().Match(text) is { Success: true } comment)
                name = comment.Groups[1].Value;
            var converted = await runner.RunAsync("ssh-keygen", ["-i", "-f", "/dev/stdin"], cancellationToken: cancellationToken, standardInput: text + "\n");
            text = converted.Success ? converted.StandardOutput.Trim() : throw NotAKey();
        }
        // A phone or a terminal may have broken it into several lines.
        if (PublicKey().Match(text.Replace("\n", "")) is not { Success: true } match)
            throw NotAKey();
        name = string.Concat((name.Trim() == "" ? match.Groups["name"].Value : name).Where(c => !char.IsControl(c))).Trim();
        if (name.Length > 100)
            throw new ArgumentException("The name can have up to 100 characters.");
        return $"{match.Groups["key"].Value} {name}".Trim();
    }

    private async Task<(SshKey Key, string Type, int Bits)?> IdentifyAsync(string user, string line, CancellationToken cancellationToken)
    {
        if (line.Trim() == "" || line.StartsWith('#'))
            return null;
        var result = await runner.RunAsync("ssh-keygen", ["-l", "-f", "/dev/stdin"], cancellationToken: cancellationToken, standardInput: line + "\n");
        return KeyLine().Match(result.StandardOutput) is { Success: true } key
            ? (new SshKey(user, key.Groups["type"].Value, key.Groups["name"].Value, key.Groups["print"].Value), key.Groups["type"].Value,
                int.Parse(key.Groups["bits"].Value, CultureInfo.InvariantCulture)) : null;
    }

    private async Task<string> RunAsAsync((string Name, int Id, string Home) account, string script, string? input, string action, CancellationToken cancellationToken) =>
        (await runner.RunAsync("runuser", ["-u", account.Name, "--", "sh", "-c", script.ReplaceLineEndings("\n"), "sh", account.Home],
            cancellationToken: cancellationToken, standardInput: input)).EnsureSuccess(action).StandardOutput;

    private async Task<(string Name, int Id, string Home)> FindAccountAsync(string user, CancellationToken cancellationToken) =>
        (await ReadAccountsAsync(cancellationToken)).Where(a => a.Name == user).Select(a => ((string, int, string)?)a).FirstOrDefault()
            ?? throw new ArgumentException("There is no such user.");

    /// <summary>Returns the accounts that can log in.</summary>
    private static async Task<IReadOnlyList<(string Name, int Id, string Home)>> ReadAccountsAsync(CancellationToken cancellationToken) =>
        (await File.ReadAllLinesAsync("/etc/passwd", cancellationToken)).Select(l => l.Split(':'))
            .Where(f => f.Length >= 7 && !f[6].EndsWith("nologin") && !f[6].EndsWith("false") && int.TryParse(f[2], out _))
            .Select(f => (f[0], int.Parse(f[2], CultureInfo.InvariantCulture), f[5])).ToList();

    private static ArgumentException NotAKey() => new("That isn't a public key. It is one line that starts with \"ssh-ed25519\" or \"ssh-rsa\".");

    private async Task<IReadOnlyList<SshKey>> GetKeysAsync(CancellationToken cancellationToken)
    {
        var keys = new List<SshKey>();
        foreach (var account in await ReadAccountsAsync(cancellationToken))
        {
            string path = $"{account.Home}/.ssh/authorized_keys";
            // Not through a link, with which somebody could have root read another file.
            if (!File.Exists(path) || new FileInfo(path).LinkTarget is not null)
                continue;
            var result = await runner.RunAsync("ssh-keygen", ["-l", "-f", path], cancellationToken: cancellationToken);
            foreach (Match key in KeyLine().Matches(result.StandardOutput))
                keys.Add(new SshKey(account.Name, key.Groups["type"].Value, key.Groups["name"].Value, key.Groups["print"].Value));
        }
        return keys;
    }

    private async Task<IReadOnlyList<string>> GetAdminsAsync(CancellationToken cancellationToken)
    {
        var group = await runner.RunAsync("getent", ["group", "sudo"], cancellationToken: cancellationToken);
        return group.StandardOutput.Trim().Split(':')[^1].Split(',', StringSplitOptions.RemoveEmptyEntries);
    }

    private async Task<Dictionary<string, string>?> ReadSettingsAsync(CancellationToken cancellationToken)
    {
        // Starting it by hand needs this folder, which systemd makes for the service.
        if (File.Exists("/usr/sbin/sshd"))
            RootFile.MakeFolder("/run/sshd", everybodyReads: true);
        // With all files that it includes, and what applies if nothing is set.
        var result = await runner.RunAsync("sshd", ["-T"], cancellationToken: cancellationToken);
        if (!result.Success)
            return null;
        return result.StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.Split(' ', 2)).Where(p => p.Length == 2)
            .DistinctBy(p => p[0]).ToDictionary(p => p[0], p => p[1].Trim());
    }

    private static int Port(Dictionary<string, string> settings) =>
        int.TryParse(settings.GetValueOrDefault("port"), NumberStyles.None, CultureInfo.InvariantCulture, out int port) ? port : 22;

    [GeneratedRegex(@"^Accepted (?<with>[\w/-]+) for (?<user>.+) from (?<address>[0-9a-fA-F.:]+)(?:%\S+)? port \d+ ssh2")]
    private static partial Regex AcceptedLine();

    [GeneratedRegex(@"^(?<time>\d+)\.\d+ \S+ sshd(?:-session)?\[(?<id>\d+)\]: (?<message>.*)$")]
    private static partial Regex JournalLine();

    // Every wrong password has a line. Those who are only let in with a key never get that far, but how it ended has one too.
    [GeneratedRegex(@"^(?:Failed (?:password|keyboard-interactive/pam) for (?:invalid user )?(?<name>.*) from (?<address>[0-9a-fA-F.:]+)(?:%\S+)? port \d+ ssh2"
        + @"|(?<end>Connection (?:closed|reset) by|Disconnected from) (?:invalid|authenticating) user (?<name>.*) (?<address>[0-9a-fA-F.:]+)(?:%\S+)? port \d+ \[preauth\])$")]
    private static partial Regex FailedLine();

    [GeneratedRegex(@"^(?<bits>\d+) (?<print>\S+) (?<name>.*) \((?<type>[^)]+)\)$", RegexOptions.Multiline)]
    private static partial Regex KeyLine();

    [GeneratedRegex(@"^(?<key>(?:ssh-ed25519|ssh-rsa|ecdsa-sha2-nistp(?:256|384|521)|sk-ssh-ed25519@openssh\.com|sk-ecdsa-sha2-nistp256@openssh\.com) [A-Za-z0-9+/]{40,}={0,2})(?: (?<name>.*))?$")]
    private static partial Regex PublicKey();

    [GeneratedRegex(@"^Comment: ""?([^""\n]*)", RegexOptions.Multiline)]
    private static partial Regex PuttyName();

    [GeneratedRegex(@"^\s*Include\s+.*/etc/ssh/sshd_config\.d/\*\.conf", RegexOptions.Multiline | RegexOptions.IgnoreCase)]
    private static partial Regex IncludesFolder();
}
