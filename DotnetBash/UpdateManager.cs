using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DotnetBash;

/// <param name="Security">Whether it fixes a security problem.</param>
/// <param name="From">The version that is installed, or null for a package that comes along with another one.</param>
public sealed record PackageUpdate(string Name, string? From, string To, bool Security);

/// <param name="Count">How many packages it was about.</param>
/// <param name="Problem">Why it failed, or null.</param>
public sealed record UpdateRun(DateTimeOffset Started, DateTimeOffset? Finished, int Count, bool SecurityOnly, string? Problem);

/// <summary>What is known about updates since the last look. Everybody on this machine can read it.</summary>
/// <param name="Daily">Whether this machine looks for updates every day.</param>
/// <param name="Checked">When it last looked, or null.</param>
/// <param name="Problem">Which sources couldn't be read then, or null.</param>
/// <param name="Security">The security fixes that wait.</param>
/// <param name="LastRun">The last time that updates were installed, or null.</param>
public sealed record UpdateReport(
    bool Daily, DateTimeOffset? Checked, string? Problem, IReadOnlyList<string> Security, UpdateRun? LastRun)
{
    private const string FilePath = "/var/lib/dotnet-linux-utils-updates/report.json";

    public static readonly UpdateReport Empty = new(false, null, null, [], null);

    public static UpdateReport Read()
    {
        try
        {
            return File.Exists(FilePath) && JsonSerializer.Deserialize<UpdateReport>(File.ReadAllText(FilePath)) is { Security: not null } report
                ? report : Empty;
        }
        catch (JsonException)
        {
            return Empty;
        }
    }

    internal void Write() => RootFile.Write(FilePath, JsonSerializer.Serialize(this), everybodyReads: true);

    /// <summary>For <see cref="HealthReader"/>.</summary>
    /// <param name="restart">Why this machine should restart, or null.</param>
    public IEnumerable<HealthCheck> Check(string? restart)
    {
        if (LastRun is { Problem: not null })
            yield return new HealthCheck(HealthLevel.Warning, "Updates", "Installing them failed", "See why on the Updates page.");
        else if (Security.Count > 0)
            yield return new HealthCheck(HealthLevel.Warning, "Updates",
                $"{Security.Count} security {(Security.Count == 1 ? "fix waits" : "fixes wait")}", "Install them on the Updates page, or with: sudo updates install security");
        if (restart is not null)
            yield return new HealthCheck(HealthLevel.Warning, "Restart needed", restart, "Restart on the Updates page, or with: sudo reboot");
    }
}

/// <param name="Waiting">What would be installed now.</param>
/// <param name="Held">Packages that somebody chose to keep as they are.</param>
/// <param name="Left">Packages with an update that can't be installed without removing others.</param>
/// <param name="Running">Whether updates are being installed now.</param>
/// <param name="Output">The end of what the last installation said, if it is running or failed.</param>
/// <param name="Restart">Why this machine should restart, or null.</param>
public sealed record UpdateOverview(
    UpdateReport Report, IReadOnlyList<PackageUpdate> Waiting, IReadOnlyList<string> Held, IReadOnlyList<string> Left,
    bool Running, string? Output, string? Restart);

/// <summary>Finds and installs updates for this machine's software. Reading needs no rights, changing has to run as root.</summary>
public sealed partial class UpdateManager(ICommandRunner runner)
{
    private const string UnitName = "pi-update";
    private const string TimerName = "pi-updates.timer";
    // What the last installation said.
    public const string LogPath = "/var/lib/dotnet-linux-utils-updates/last.log";
    private const string Program = "/opt/dotnet-linux-utils/DotnetLinuxUtils";

    // Adds packages that an update needs, such as a new kernel, but never removes any.
    private static readonly string[] Upgrade = ["upgrade", "--with-new-pkgs"];

    public async Task<UpdateOverview> GetAsync(CancellationToken cancellationToken = default)
    {
        bool running = await IsRunningAsync(cancellationToken);
        var report = UpdateReport.Read();
        // While updates are installed, the list changes all the time.
        var waiting = running ? [] : await FindAsync(cancellationToken);
        string[] held = Lines((await runner.RunAsync("apt-mark", ["showhold"], cancellationToken: cancellationToken)).StandardOutput);
        var all = running ? [] : ParseUpgradable((await runner.RunAsync("apt", ["list", "--upgradable"], cancellationToken: cancellationToken)).StandardOutput);
        string? output = (running || report.LastRun is { Problem: not null }) && File.Exists(LogPath)
            ? string.Join('\n', File.ReadLines(LogPath).TakeLast(30)) : null;
        return new UpdateOverview(report, waiting, held, all.Except(held).Except(waiting.Select(w => w.Name)).ToList(), running, output, FindRestartReason());
    }

    /// <summary>Asks the sources what is new. Needs to run as root.</summary>
    public async Task CheckAsync(CancellationToken cancellationToken = default)
    {
        await EnsureIdleAsync(cancellationToken);
        var result = await runner.RunAsync("apt-get", ["-o", "DPkg::Lock::Timeout=60", "update"], TimeSpan.FromMinutes(4), cancellationToken);
        // It succeeds if some sources can't be read, and then goes on with what it knew.
        var problems = Lines(result.StandardError).Where(l => l.StartsWith("E:") || l.StartsWith("W: Failed") || l.StartsWith("W: An error") || l.StartsWith("W: GPG"))
            .Select(l => l[2..].Trim()).Distinct().ToList();
        if (result.TimedOut)
            problems = ["The sources took too long to answer"];
        await StoreAsync(r => r with
        {
            Checked = DateTimeOffset.Now,
            Problem = problems.Count > 0 ? string.Join(" ", problems.Take(3)) : result.Success ? null : "Looking for updates failed"
        }, cancellationToken);
        if (!result.Success)
            throw new InvalidOperationException(problems.Count > 0 ? problems[0] : "Looking for updates failed.");
    }

    /// <summary>Turns looking for updates every day on or off. Needs to run as root.</summary>
    public async Task SetDailyAsync(bool on, CancellationToken cancellationToken = default)
    {
        (await runner.RunAsync("systemctl", [on ? "enable" : "disable", "--now", TimerName], cancellationToken: cancellationToken)).EnsureSuccess("Changing the timer");
        (UpdateReport.Read() with { Daily = on }).Write();
    }

    /// <summary>Keeps a package as it is, or lets it be updated again. Needs to run as root.</summary>
    public async Task HoldAsync(string name, bool hold, CancellationToken cancellationToken = default)
    {
        if (!PackageName().IsMatch(name))
            throw new ArgumentException("That can't be the name of a package.");
        var installed = await runner.RunAsync("dpkg-query", ["-W", "-f", "${db:Status-Status}", "--", name], cancellationToken: cancellationToken);
        if (!installed.StandardOutput.StartsWith("installed"))
            throw new ArgumentException($"There is no package {name} on this machine.");
        await EnsureIdleAsync(cancellationToken);
        (await runner.RunAsync("apt-mark", [hold ? "hold" : "unhold", name], cancellationToken: cancellationToken)).EnsureSuccess("Changing the package");
        await StoreAsync(r => r, cancellationToken);
    }

    /// <summary>Starts installing updates in the background, so that it goes on if the connection is lost. Needs to run as root.</summary>
    public async Task StartAsync(bool securityOnly, CancellationToken cancellationToken = default)
    {
        await EnsureIdleAsync(cancellationToken);
        if (await new BackupManager(runner).IsRunningAsync(cancellationToken))
            throw new InvalidOperationException("A backup is running. Try again when it has finished.");
        if ((await FindAsync(cancellationToken)).All(p => securityOnly && !p.Security))
            throw new InvalidOperationException(securityOnly ? "No security fixes are waiting." : "No updates are waiting.");
        (await runner.RunAsync("systemd-run", ["--quiet", "--collect", $"--unit={UnitName}", "--setenv=HOME=/root", Program, "run-update",
            securityOnly ? "security" : "all"], cancellationToken: cancellationToken)).EnsureSuccess("Starting the updates");
    }

    /// <summary>Installs updates. systemd runs it, see <see cref="StartAsync"/>.</summary>
    /// <param name="log">Tells how it goes.</param>
    public async Task<bool> InstallAsync(bool securityOnly, Action<string> log, CancellationToken cancellationToken = default)
    {
        var updates = (await FindAsync(cancellationToken)).Where(p => !securityOnly || p.Security).ToList();
        var run = new UpdateRun(DateTimeOffset.Now, null, updates.Count, securityOnly, null);
        await StoreAsync(r => r with { LastRun = run }, cancellationToken);

        string[] what = securityOnly ? ["install", "--only-upgrade", "--", .. updates.Select(p => p.Name)] : Upgrade;
        // Nobody can answer questions, so changed settings files stay as they are. dpkg puts the new ones beside them.
        string[] options = ["-y", "--no-remove", "-o", "DPkg::Lock::Timeout=300", "-o", "Dpkg::Options::=--force-confdef",
            "-o", "Dpkg::Options::=--force-confold", "-o", "Dpkg::Use-Pty=0"];
        log($"Installing {updates.Count} updates");
        // Into a file, so that the page can show it while it runs.
        var result = await runner.RunAsync("bash", ["-c", "exec \"${@:2}\" >\"$1\" 2>&1", "bash", LogPath,
            "env", "DEBIAN_FRONTEND=noninteractive", "APT_LISTCHANGES_FRONTEND=none", "apt-get", .. options, .. what], TimeSpan.FromHours(3), cancellationToken);
        string? problem = result.TimedOut ? "It took too long and was stopped." : result.Success ? null : "Installing the updates failed.";
        await StoreAsync(r => r with { LastRun = run with { Finished = DateTimeOffset.Now, Problem = problem } }, cancellationToken);
        log(problem ?? "Done");
        return problem is null;
    }

    /// <summary>Restarts this machine in a moment. Needs to run as root.</summary>
    public async Task RestartAsync(CancellationToken cancellationToken = default)
    {
        await EnsureIdleAsync(cancellationToken);
        if (await new BackupManager(runner).IsRunningAsync(cancellationToken))
            throw new InvalidOperationException("A backup is running. Try again when it has finished.");
        // Late enough for the answer to arrive.
        (await runner.RunAsync("systemd-run", ["--quiet", "--collect", "--on-active=2", "systemctl", "reboot"], cancellationToken: cancellationToken))
            .EnsureSuccess("Restarting");
    }

    /// <summary>Returns why this machine should restart, or null.</summary>
    public static string? FindRestartReason()
    {
        const string marker = "/run/reboot-required", modules = "/lib/modules", release = "/proc/sys/kernel/osrelease";
        if (Directory.Exists(modules) && File.Exists(release)
            && FindNewerKernel(File.ReadAllText(release).Trim(), Directory.GetDirectories(modules).Select(d => Path.GetFileName(d))) is string kernel)
            return $"To use the new kernel, {kernel}";
        return File.Exists(marker) ? "To finish updating" : null;
    }

    /// <summary>Returns the newest kernel of the same kind as the running one, or null if that is running.</summary>
    /// <remarks>A Raspberry Pi has kernels for several models side by side, such as 6.18.65+rpt-rpi-2712 and 6.18.65+rpt-rpi-v8.</remarks>
    public static string? FindNewerKernel(string running, IEnumerable<string> installed)
    {
        if (Kernel().Match(running) is not { Success: true } match)
            return null;
        var version = Parse(match);
        return installed.Select(k => (Name: k, Match: Kernel().Match(k)))
            .Where(k => k.Match.Success && k.Match.Groups["kind"].Value == match.Groups["kind"].Value && Parse(k.Match).CompareTo(version) > 0)
            .OrderBy(k => Parse(k.Match)).Select(k => k.Name).LastOrDefault();

        static (int, int, int, int) Parse(Match m) => (Number(m, "major"), Number(m, "minor"), Number(m, "patch"), Number(m, "build"));
        static int Number(Match m, string group) => int.TryParse(m.Groups[group].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int n) ? n : 0;
    }

    /// <summary>Parses what apt-get would do: "Inst curl [8.14.1-2] (8.14.1-2+deb13u1 Debian-Security:13/stable-security [arm64])".</summary>
    public static IReadOnlyList<PackageUpdate> ParseSimulation(string output) =>
        InstallLine().Matches(output).Select(m => new PackageUpdate(
            m.Groups["name"].Value, m.Groups["from"].Success ? m.Groups["from"].Value : null, m.Groups["to"].Value,
            m.Groups["origin"].Value.Contains("-security", StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(p => p.Security).ThenBy(p => p.Name, StringComparer.Ordinal).ToList();

    /// <summary>Parses lines such as "curl/stable-security 8.14.1-2+deb13u1 arm64 [upgradable from: 8.14.1-2]".</summary>
    public static IReadOnlyList<string> ParseUpgradable(string output) =>
        Lines(output).Where(l => l.Contains("[upgradable from:")).Select(l => l[..l.IndexOf('/')]).Distinct().ToList();

    private async Task<IReadOnlyList<PackageUpdate>> FindAsync(CancellationToken cancellationToken)
    {
        var result = await runner.RunAsync("apt-get", ["--simulate", "-o", "Debug::NoLocking=1", .. Upgrade], cancellationToken: cancellationToken);
        return ParseSimulation(result.EnsureSuccess("Reading the updates").StandardOutput);
    }

    private async Task StoreAsync(Func<UpdateReport, UpdateReport> change, CancellationToken cancellationToken)
    {
        IReadOnlyList<string> security;
        try
        {
            security = (await FindAsync(cancellationToken)).Where(p => p.Security).Select(p => p.Name).ToList();
        }
        catch (CommandFailedException)
        {
            // Such as after an installation that broke halfway. That is reported by itself.
            security = [];
        }
        change(UpdateReport.Read() with { Security = security }).Write();
    }

    private async Task EnsureIdleAsync(CancellationToken cancellationToken)
    {
        if (await IsRunningAsync(cancellationToken))
            throw new InvalidOperationException("Updates are being installed. Try again when that has finished.");
    }

    private async Task<bool> IsRunningAsync(CancellationToken cancellationToken) =>
        (await runner.RunAsync("systemctl", ["is-active", $"{UnitName}.service"], cancellationToken: cancellationToken)).StandardOutput.Trim() is "active" or "activating";

    private static string[] Lines(string text) => text.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

    [GeneratedRegex(@"^Inst (?<name>[^ :]+)\S* (?:\[(?<from>[^\]]*)\] )?\((?<to>\S+) (?<origin>[^\[]*)\[", RegexOptions.Multiline)]
    private static partial Regex InstallLine();

    [GeneratedRegex(@"^[a-z0-9][a-z0-9+.-]{1,99}\z")]
    private static partial Regex PackageName();

    [GeneratedRegex(@"^(?<major>\d+)\.(?<minor>\d+)\.(?<patch>\d+)(?:-(?<build>\d+))?(?<kind>.*)$")]
    private static partial Regex Kernel();
}
