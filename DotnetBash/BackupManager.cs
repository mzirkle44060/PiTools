using System.Globalization;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace DotnetBash;

/// <summary>A drive that backups can go to.</summary>
public sealed record BackupDrive(string MountPoint, long FreeBytes, long TotalBytes);

/// <param name="Paths">The folders in it.</param>
public sealed record BackupSnapshot(string Id, DateTimeOffset Time, string Machine, IReadOnlyList<string> Paths);

public sealed record BackupEntry(string Name, string Path, bool IsFolder, long Bytes, DateTimeOffset Modified);

/// <param name="Path">What was asked for, or empty for everything.</param>
/// <param name="Target">The folder that it goes to.</param>
public sealed record BackupRestore(
    string DestinationId, string Snapshot, string Path, string Target,
    DateTimeOffset Started, DateTimeOffset? Finished = null, string? Problem = null);

/// <param name="PublicKey">What another Pi has to accept before backups can go there.</param>
/// <param name="PasswordSaved">Whether somebody said that they keep the recovery password somewhere else.</param>
/// <param name="Running">Whether a backup is running now.</param>
/// <param name="Restoring">Whether <paramref name="Restore"/> is running now.</param>
/// <param name="Restore">The last time that something was brought back, or null.</param>
public sealed record BackupOverview(
    BackupPlan Plan, IReadOnlyList<BackupDestination> Destinations, BackupReport Report, IReadOnlyList<BackupDrive> Drives,
    IReadOnlyList<FoundDatabase> Databases, string PublicKey, bool PasswordSaved, bool Running, bool Restoring, BackupRestore? Restore);

/// <summary>
/// Backs up this machine with restic, which encrypts everything and stores what didn't change only once. Each destination
/// holds complete backups of its own. Needs to run as root, except where noted.
/// </summary>
public sealed partial class BackupManager(ICommandRunner runner)
{
    public const string ServiceName = "pi-backup";
    public const string RestoredFolder = "/var/restored";

    private const string Folder = "/etc/dotnet-linux-utils/backup";
    private const string SettingsPath = $"{Folder}/settings.json";
    // Encrypts the backups. The same for all destinations, so that there is only one to keep safe.
    private const string PasswordPath = $"{Folder}/password";
    // Has the passwords and sign-ins. rclone renews the sign-ins in it by itself, so only sections are added and removed.
    private const string RclonePath = $"{Folder}/rclone.conf";
    private const string KeyPath = $"{Folder}/ssh-key";
    private const string RestorePath = $"{Folder}/restore.json";
    private const string TimerFolder = $"/etc/systemd/system/{ServiceName}.timer.d";
    private const string RestoreUnit = "pi-restore";
    private const string ExportFolder = $"{BackupReport.Folder}/export";
    private const string CacheFolder = "/var/cache/dotnet-linux-utils-backup";
    private const string Program = "/opt/dotnet-linux-utils/DotnetLinuxUtils";

    // Letters and digits that can't be mistaken for each other.
    private const string PasswordCharacters = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";

    private static readonly TimeSpan ShortTimeout = TimeSpan.FromMinutes(4);
    private static readonly TimeSpan LongTimeout = TimeSpan.FromHours(20);

    private static readonly string[] SettingsPaths =
    [
        "/etc", "/root", "/usr/local", "/var/spool/cron", "/boot/firmware/config.txt", "/boot/firmware/cmdline.txt",
        "/boot/config.txt", "/boot/cmdline.txt", "/opt/dotnet-linux-utils/configuration.json"
    ];

    // Can be downloaded or made again, and changes a lot.
    private static readonly string[] Excluded =
        ["/home/*/.cache", "/root/.cache", "/home/*/.local/share/Trash", "/home/*/.nuget/packages", "/home/*/.npm", "node_modules", RestoredFolder];

    /// <param name="PasswordSaved">See <see cref="BackupOverview"/>.</param>
    private sealed record Settings(BackupPlan Plan, IReadOnlyList<BackupDestination> Destinations, bool PasswordSaved)
    {
        public static readonly Settings Default = new(BackupPlan.Default, [], false);
    }

    public async Task<BackupOverview> GetOverviewAsync(CancellationToken cancellationToken = default)
    {
        await PrepareAsync(cancellationToken);
        var settings = ReadSettings();
        return new BackupOverview(settings.Plan, settings.Destinations, BackupReport.Read(), await GetDrivesAsync(cancellationToken),
            await new DatabaseDumper(runner).FindAsync(cancellationToken), File.ReadAllText($"{KeyPath}.pub").Trim(), settings.PasswordSaved,
            await IsRunningAsync(cancellationToken), await IsActiveAsync(RestoreUnit, cancellationToken), ReadJson<BackupRestore>(RestorePath));
    }

    /// <summary>Whether a backup is running now. Needs no rights.</summary>
    public Task<bool> IsRunningAsync(CancellationToken cancellationToken = default) => IsActiveAsync(ServiceName, cancellationToken);

    public async Task SetPlanAsync(BackupPlan plan, CancellationToken cancellationToken = default) =>
        await SaveAsync(ReadSettings() with { Plan = plan.Check() }, cancellationToken);

    /// <summary>Sets up a destination after trying it.</summary>
    /// <returns>Whether earlier backups were found there.</returns>
    public async Task<bool> AddDestinationAsync(NewBackupDestination entered, CancellationToken cancellationToken = default)
    {
        await PrepareAsync(cancellationToken);
        var destination = entered.Check();
        var settings = ReadSettings();
        if (settings.Destinations.Any(d => d with { Id = "", User = "" } == destination with { Id = "", User = "" }))
            throw new ArgumentException("Backups go there already.");
        if (settings.Destinations.Count >= 10)
            throw new ArgumentException("At most 10 places are possible.");
        if (destination.Place == BackupPlace.Drive && (await GetDrivesAsync(cancellationToken)).All(d => d.MountPoint != destination.Share))
            throw new ArgumentException($"There is no other drive at {destination.Share}.");

        bool hasSection = destination.Place is not (BackupPlace.Drive or BackupPlace.Pi);
        if (hasSection)
        {
            string section = await MakeRcloneSectionAsync(destination.Id, entered, destination, cancellationToken);
            RootFile.Write(RclonePath, (File.Exists(RclonePath) ? File.ReadAllText(RclonePath).TrimEnd() + "\n\n" : "") + section);
        }
        bool existing;
        try
        {
            existing = await OpenAsync(destination, cancellationToken);
        }
        catch
        {
            if (hasSection)
                await ForgetSectionAsync(destination.Id);
            throw;
        }

        // Read again, because trying it can take minutes.
        settings = ReadSettings();
        await SaveAsync(settings with { Destinations = [.. settings.Destinations, destination] }, cancellationToken);
        return existing;
    }

    /// <summary>Stops backing up to a destination. The backups that are there stay.</summary>
    public async Task RemoveDestinationAsync(string id, CancellationToken cancellationToken = default)
    {
        var destination = Find(id);
        if (await IsRunningAsync(cancellationToken))
            throw new InvalidOperationException("A backup is running. Try again when it has finished.");
        var settings = ReadSettings();
        await SaveAsync(settings with { Destinations = settings.Destinations.Where(d => d.Id != id).ToList() }, cancellationToken);
        if (destination.Place is not (BackupPlace.Drive or BackupPlace.Pi))
            await ForgetSectionAsync(id);
    }

    /// <summary>Returns the password that opens the backups.</summary>
    public async Task<string> GetPasswordAsync(CancellationToken cancellationToken = default)
    {
        await PrepareAsync(cancellationToken);
        return File.ReadAllText(PasswordPath).Trim();
    }

    /// <summary>Records that somebody keeps the password somewhere else.</summary>
    public Task SetPasswordSavedAsync(CancellationToken cancellationToken = default) =>
        SaveAsync(ReadSettings() with { PasswordSaved = true }, cancellationToken);

    /// <summary>Uses the password of an earlier installation, to get at the backups that it made.</summary>
    public async Task SetPasswordAsync(string password, CancellationToken cancellationToken = default)
    {
        password = password.Trim();
        if (password.Length is < 12 or > 200 || password.Any(char.IsControl))
            throw new ArgumentException("That isn't a recovery password.");
        if (ReadSettings().Destinations.Count > 0)
            throw new InvalidOperationException("Remove all places first. The backups there need the password that is in use now.");
        RootFile.Write(PasswordPath, password + "\n");
        await SetPasswordSavedAsync(cancellationToken);
    }

    /// <summary>Starts a backup in the background.</summary>
    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        if (ReadSettings().Destinations.Count == 0)
            throw new InvalidOperationException("Choose where the backups go first.");
        if (await IsActiveAsync(RestoreUnit, cancellationToken))
            throw new InvalidOperationException("Files are being brought back. Try again when that has finished.");
        // Does nothing if one is running.
        (await runner.RunAsync("systemctl", ["start", "--no-block", $"{ServiceName}.service"], cancellationToken: cancellationToken))
            .EnsureSuccess("Starting the backup");
    }

    /// <summary>Backs up to every destination. systemd runs it, see Packaging/pi-backup.service.</summary>
    /// <param name="log">Tells how it goes.</param>
    /// <returns>Whether every destination has a new backup.</returns>
    public async Task<bool> RunAsync(Action<string> log, CancellationToken cancellationToken = default)
    {
        await PrepareAsync(cancellationToken);
        var settings = ReadSettings();
        if (settings.Destinations.Count == 0)
            throw new InvalidOperationException("Choose where the backups go first.");

        ClearExport();
        bool allGood = true;
        try
        {
            var (paths, notes) = await CollectAsync(settings.Plan, log, cancellationToken);
            foreach (var destination in settings.Destinations)
            {
                log($"Backing up to {destination.Name}");
                UpdateReport(destination, r => r with { Started = DateTimeOffset.Now });
                try
                {
                    var made = await BackUpAsync(destination, settings, paths, cancellationToken);
                    string[] allNotes = [.. notes, .. made.Unread is { } unread ? [unread] : Array.Empty<string>()];
                    UpdateReport(destination, r => r with
                    {
                        Finished = DateTimeOffset.Now, LastGood = DateTimeOffset.Now, Problem = null,
                        Note = allNotes.Length == 0 ? null : string.Join(". ", allNotes.Select(n => n.TrimEnd('.'))) + ".",
                        Files = made.Files, Bytes = made.Bytes, NewBytes = made.NewBytes
                    });
                    log($"Done: {made.Files} files, {HealthReader.FormatSize(made.Bytes)}, of which {HealthReader.FormatSize(made.NewBytes)} new");
                    await CleanUpAsync(destination, settings.Plan, log, cancellationToken);
                }
                catch (Exception ex) when (ex is CommandFailedException or IOException or UnauthorizedAccessException or InvalidOperationException)
                {
                    allGood = false;
                    log($"Failed: {ex.Message}");
                    UpdateReport(destination, r => r with { Finished = DateTimeOffset.Now, Problem = ex.Message, Note = null });
                }
            }
        }
        finally
        {
            // It has whole databases in it.
            ClearExport();
        }
        return allGood;
    }

    /// <summary>Returns the backups at a destination, the newest first.</summary>
    public async Task<IReadOnlyList<BackupSnapshot>> GetSnapshotsAsync(string id, CancellationToken cancellationToken = default)
    {
        var destination = Find(id);
        await EnsureReachableAsync(destination, cancellationToken);
        var result = Ensure(await ResticAsync(destination, ["snapshots", "--no-lock", "--json"], ShortTimeout, cancellationToken));
        return ParseSnapshots(result.StandardOutput);
    }

    public static IReadOnlyList<BackupSnapshot> ParseSnapshots(string json) =>
        (JsonNode.Parse(json) as JsonArray ?? []).Select(s => new BackupSnapshot(
            (string)s!["short_id"]!, (DateTimeOffset)s["time"]!, (string?)s["hostname"] ?? "",
            (s["paths"] as JsonArray ?? []).Select(p => (string)p!).ToList()))
        .OrderByDescending(s => s.Time).ToList();

    /// <summary>Returns what is in one folder of a backup: folders first, then files.</summary>
    /// <param name="path">A full path, or empty for the top.</param>
    public async Task<IReadOnlyList<BackupEntry>> BrowseAsync(
        string id, string snapshot, string path, CancellationToken cancellationToken = default)
    {
        var destination = Find(id);
        path = CheckPath(path);
        await EnsureReachableAsync(destination, cancellationToken);
        var result = Ensure(await ResticAsync(destination,
            ["ls", "--no-lock", "--json", CheckSnapshot(snapshot), path == "" ? "/" : path], ShortTimeout, cancellationToken));
        return ParseEntries(result.StandardOutput, path);
    }

    /// <param name="path">The folder to list, without a slash at the end.</param>
    public static IReadOnlyList<BackupEntry> ParseEntries(string lines, string path) =>
        lines.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => JsonNode.Parse(line)!)
            // Without the line about the backup itself, and the one about the folder itself.
            .Where(n => (string?)n["path"] is string full && full.StartsWith(path + "/") && full.LastIndexOf('/') == path.Length)
            .Select(n => new BackupEntry((string)n["name"]!, (string)n["path"]!, (string?)n["type"] == "dir",
                (long?)n["size"] ?? 0, (DateTimeOffset?)n["mtime"] ?? default))
            .OrderByDescending(e => e.IsFolder).ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>Starts bringing back a file or folder, in the background. It goes to a folder of its own, never over anything.</summary>
    /// <param name="path">A full path, or empty for everything.</param>
    /// <returns>The folder that it goes to.</returns>
    public async Task<string> StartRestoreAsync(string id, string snapshot, string path, CancellationToken cancellationToken = default)
    {
        path = CheckPath(path);
        CheckSnapshot(snapshot);
        if (await IsRunningAsync(cancellationToken))
            throw new InvalidOperationException("A backup is running. Try again when it has finished.");
        if (await IsActiveAsync(RestoreUnit, cancellationToken))
            throw new InvalidOperationException("Files are being brought back already.");
        var made = (await GetSnapshotsAsync(id, cancellationToken)).FirstOrDefault(s => s.Id == snapshot)
            ?? throw new ArgumentException("There is no such backup.");

        string target = $"{RestoredFolder}/{made.Time.ToLocalTime():yyyy-MM-dd_HHmm}";
        WriteJson(RestorePath, new BackupRestore(id, snapshot, path, target, DateTimeOffset.Now));
        // The details are in the file, because systemd gives some characters in arguments a meaning.
        (await runner.RunAsync("systemd-run", ["--quiet", "--collect", $"--unit={RestoreUnit}", "--property=Nice=10",
            "--property=IOSchedulingClass=idle", "--setenv=HOME=/root", Program, "run-restore"], cancellationToken: cancellationToken))
            .EnsureSuccess("Starting to bring the files back");
        return target;
    }

    /// <summary>Does what <see cref="StartRestoreAsync"/> asked for. systemd runs it.</summary>
    public async Task RestoreAsync(CancellationToken cancellationToken = default)
    {
        var restore = ReadJson<BackupRestore>(RestorePath) ?? throw new InvalidOperationException("Nothing was asked for.");
        try
        {
            await RestoreAsync(restore, cancellationToken);
            WriteJson(RestorePath, restore with { Finished = DateTimeOffset.Now });
        }
        catch (Exception ex) when (ex is CommandFailedException or IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            WriteJson(RestorePath, restore with { Finished = DateTimeOffset.Now, Problem = ex.Message });
            throw;
        }
    }

    private async Task RestoreAsync(BackupRestore restore, CancellationToken cancellationToken)
    {
        var destination = Find(restore.DestinationId);
        await EnsureReachableAsync(destination, cancellationToken);

        // A full disk would stop everything else on this machine.
        var (program, arguments) = ResticCommand(destination,
            ["ls", "--no-lock", "--long", "--recursive", restore.Snapshot, restore.Path == "" ? "/" : restore.Path]);
        var size = Ensure(await runner.RunAsync("bash",
            ["-c", "set -o pipefail; \"$@\" | awk '/^-/ { bytes += $4 } END { printf \"%.0f\", bytes }'", "bash", program, .. arguments],
            LongTimeout, cancellationToken));
        long needed = long.Parse(size.StandardOutput.Trim(), CultureInfo.InvariantCulture);
        RootFile.MakeFolder(RestoredFolder, everybodyReads: true);
        long free = new DriveInfo(RestoredFolder).AvailableFreeSpace;
        if (needed + 1_000_000_000 > free)
            throw new InvalidOperationException(
                $"There isn't enough room for it: it needs {HealthReader.FormatSize(needed)}, and {HealthReader.FormatSize(free)} is free. Bring back a part of it.");

        // Escaped, because restic reads it as a pattern.
        string[] include = restore.Path == "" ? [] : ["--include", PatternCharacter().Replace(restore.Path, @"\$0")];
        Ensure(await ResticAsync(destination, ["restore", "--no-lock", restore.Snapshot, "--target", restore.Target, .. include], LongTimeout, cancellationToken));
    }

    /// <summary>Exports what can't be copied as it is, and returns the paths to back up and what is missing.</summary>
    private async Task<(IReadOnlyList<string> Paths, IReadOnlyList<string> Notes)> CollectAsync(
        BackupPlan plan, Action<string> log, CancellationToken cancellationToken)
    {
        var paths = new List<string>();
        var notes = new List<string>();
        RootFile.MakeFolder(BackupReport.Folder, everybodyReads: true);
        RootFile.MakeFolder(ExportFolder);
        if (plan.Settings)
        {
            paths.AddRange(SettingsPaths.Where(Path.Exists));
            var packages = await runner.RunAsync("apt-mark", ["showmanual"], cancellationToken: cancellationToken);
            RootFile.Write($"{ExportFolder}/packages.txt", packages.StandardOutput);
        }
        if (plan.Homes)
            paths.Add("/home");
        if (plan.Databases)
        {
            log("Exporting databases");
            string folder = $"{ExportFolder}/databases";
            RootFile.MakeFolder(folder);
            notes.AddRange(await new DatabaseDumper(runner).DumpAsync(folder, cancellationToken));
        }
        if (plan.Settings || plan.Databases)
            paths.Add(ExportFolder);
        foreach (string folder in plan.Folders)
        {
            if (Directory.Exists(folder))
                paths.Add(folder);
            else
                notes.Add($"{folder} is missing");
        }
        foreach (string note in notes)
            log(note);
        return (paths, notes);
    }

    private async Task<(long Files, long Bytes, long NewBytes, string? Unread)> BackUpAsync(
        BackupDestination destination, Settings settings, IReadOnlyList<string> paths, CancellationToken cancellationToken)
    {
        await OpenAsync(destination, cancellationToken);
        // Left behind by a backup that was cut off. Leaves those alone that are in use.
        await ResticAsync(destination, ["unlock"], ShortTimeout, cancellationToken);

        // The backups on one drive don't belong in those on another.
        var excluded = Excluded.Concat(settings.Destinations.Where(d => d.Place == BackupPlace.Drive).Select(d => $"{d.Share}/{d.Folder}"));
        var result = await ResticAsync(destination, ["backup", "--json", "--host", Environment.MachineName, "--tag", ServiceName, "--exclude-caches",
            .. excluded.Select(e => $"--exclude={e}"), "--", .. paths], LongTimeout, cancellationToken);
        // 3 means that it was made, but some files couldn't be read.
        if (result.ExitCode != 3)
            Ensure(result);
        var summary = result.StandardOutput.Split('\n').Where(l => l.Contains("\"message_type\":\"summary\"")).Select(l => JsonNode.Parse(l)).LastOrDefault()
            ?? throw new CommandFailedException("Backing up", result);
        string? unread = result.ExitCode == 3 && FirstUnread(result.StandardError) is { } file ? $"Some files couldn't be read, such as {file}" : null;
        return ((long)summary["total_files_processed"]!, (long)summary["total_bytes_processed"]!, (long)summary["data_added"]!, unread);
    }

    /// <summary>Removes backups that are too old, and once a week frees their space and looks for damage.</summary>
    private async Task CleanUpAsync(BackupDestination destination, BackupPlan plan, Action<string> log, CancellationToken cancellationToken)
    {
        bool weekly = BackupReport.Read().Results.FirstOrDefault(r => r.Id == destination.Id)?.Checked is not { } last
            || DateTimeOffset.Now - last > TimeSpan.FromDays(6.5);
        Ensure(await ResticAsync(destination, ["forget", "--host", Environment.MachineName, "--tag", ServiceName, "--group-by", "host",
            "--keep-daily", Text(plan.Daily), "--keep-weekly", Text(plan.Weekly), "--keep-monthly", Text(plan.Monthly),
            .. weekly ? ["--prune"] : Array.Empty<string>()], LongTimeout, cancellationToken));
        if (!weekly)
            return;
        log("Checking the stored backups");
        Ensure(await ResticAsync(destination, ["check"], LongTimeout, cancellationToken));
        UpdateReport(destination, r => r with { Checked = DateTimeOffset.Now });

        static string Text(int number) => number.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>Makes sure that backups can be stored at a destination, and starts a new collection there if there is none.</summary>
    /// <returns>Whether there was one.</returns>
    private async Task<bool> OpenAsync(BackupDestination destination, CancellationToken cancellationToken)
    {
        await EnsureReachableAsync(destination, cancellationToken);
        var found = await ResticAsync(destination, ["cat", "config", "--no-lock"], ShortTimeout, cancellationToken);
        if (found.Success)
            return true;
        if (found.StandardError.Contains("wrong password"))
            throw new InvalidOperationException(
                "That folder has backups that were made with another recovery password. Choose another folder, or enter that password under Recovery password first.");
        // An error that has nothing to do with it, such as a wrong login, comes back here and is reported then.
        Ensure(await ResticAsync(destination, ["init"], ShortTimeout, cancellationToken));
        return false;
    }

    private async Task EnsureReachableAsync(BackupDestination destination, CancellationToken cancellationToken)
    {
        // Without the drive, the backup would silently fill the disk that this machine runs from.
        if (destination.Place == BackupPlace.Drive
            && !(await runner.RunAsync("mountpoint", ["--quiet", "--", destination.Share], cancellationToken: cancellationToken)).Success)
            throw new InvalidOperationException($"The drive isn't at {destination.Share}. Check that it is plugged in and mounted.");

        (string Host, int Port)? server = destination.Place switch
        {
            BackupPlace.Pi => (destination.Address, 22),
            BackupPlace.Share => (destination.Address, 445),
            BackupPlace.S3 when new Uri(destination.Address) is var uri => (uri.Host, uri.Port),
            _ => null
        };
        if (server is not var (host, port))
            return;
        // rclone would keep trying for minutes, and then not say why.
        using var socket = new TcpClient();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        stop.CancelAfter(TimeSpan.FromSeconds(15));
        try
        {
            await socket.ConnectAsync(host, port, stop.Token);
        }
        catch (Exception ex) when (ex is SocketException or OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            throw new InvalidOperationException(ex is SocketException { SocketErrorCode: SocketError.HostNotFound or SocketError.TryAgain or SocketError.NoData }
                ? $"There is no machine with the name {host}."
                : ex is SocketException { SocketErrorCode: SocketError.ConnectionRefused }
                ? $"{host} is there, but doesn't accept such connections (port {port})."
                : $"{host} doesn't answer.");
        }
    }

    private async Task<IReadOnlyList<BackupDrive>> GetDrivesAsync(CancellationToken cancellationToken)
    {
        var all = await new DiskManager(runner).GetSpaceAsync(cancellationToken);
        string? system = all.FirstOrDefault(d => d.MountPoint == "/")?.Device;
        return all.Where(d => d.Device != system && d.MountPoint != "/" && !d.MountPoint.StartsWith("/boot") && !d.MountPoint.StartsWith("/run/"))
            .DistinctBy(d => d.MountPoint).Select(d => new BackupDrive(d.MountPoint, d.FreeBytes, d.TotalBytes)).ToList();
    }

    private Task<CommandResult> ResticAsync(
        BackupDestination destination, IEnumerable<string> arguments, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var (program, all) = ResticCommand(destination, arguments);
        return runner.RunAsync(program, all, timeout, cancellationToken);
    }

    private static (string Program, IReadOnlyList<string> Arguments) ResticCommand(BackupDestination destination, IEnumerable<string> arguments)
    {
        string inside = destination.Share == "" ? destination.Folder : $"{destination.Share}/{destination.Folder}";
        string[] repository = destination.Place switch
        {
            BackupPlace.Drive => ["-r", inside],
            // The parts can't have spaces or quotes in them, see NewBackupDestination.
            BackupPlace.Pi => ["-r", $"sftp:{destination.User}@{destination.Address}:{destination.Folder}", "-o",
                $"sftp.command=ssh -i {KeyPath} -o BatchMode=yes -o IdentitiesOnly=yes -o ConnectTimeout=15 -o ServerAliveInterval=15 "
                + $"-o UserKnownHostsFile={Folder}/known_hosts -o StrictHostKeyChecking=accept-new {destination.User}@{destination.Address} -s sftp"],
            _ => ["-r", $"rclone:{destination.Id}:{inside}", "-o", $"rclone.args=serve restic --stdio --config {RclonePath}"]
        };
        // Go programs use less memory, and restic reports its progress once instead of 60 times a second.
        return ("env", ["GOGC=30", "RESTIC_PROGRESS_FPS=0.001", "restic", "--password-file", PasswordPath, "--cache-dir", CacheFolder, .. repository, .. arguments]);
    }

    /// <summary>Returns the lines for rclone's settings that log in to a destination.</summary>
    private async Task<string> MakeRcloneSectionAsync(
        string id, NewBackupDestination entered, BackupDestination destination, CancellationToken cancellationToken)
    {
        string secret = entered.Secret.Trim();
        (string Name, string Value)[] lines = destination.Place switch
        {
            BackupPlace.Share => [("type", "smb"), ("host", destination.Address), ("user", destination.User), ("pass", await ObscureAsync(entered.Secret, cancellationToken))],
            BackupPlace.B2 => [("type", "b2"), ("account", destination.User), ("key", secret), ("hard_delete", "true")],
            BackupPlace.S3 => [("type", "s3"), ("provider", "Other"), ("endpoint", destination.Address),
                ("access_key_id", destination.User), ("secret_access_key", secret), ("no_check_bucket", "true")],
            BackupPlace.OneDrive => await OneDriveAsync(ParseToken(secret), cancellationToken),
            _ => [("type", "drive"), ("scope", "drive.file"), ("token", ParseToken(secret).ToJsonString()),
                .. entered.ClientId.Trim() == "" ? [] : new[] { ("client_id", entered.ClientId.Trim()), ("client_secret", entered.ClientSecret.Trim()) }]
        };
        return $"[{id}]\n{string.Concat(lines.Select(l => $"{l.Name} = {l.Value}\n"))}";
    }

    /// <summary>Asks Microsoft which drive the sign-in is for, which rclone needs to know.</summary>
    private static async Task<(string, string)[]> OneDriveAsync(JsonObject token, CancellationToken cancellationToken)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", (string)token["access_token"]!);
        try
        {
            var drive = JsonNode.Parse(await http.GetStringAsync("https://graph.microsoft.com/v1.0/me/drive", cancellationToken));
            return [("type", "onedrive"), ("token", token.ToJsonString()), ("drive_id", (string)drive!["id"]!), ("drive_type", (string)drive["driveType"]!)];
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            throw new InvalidOperationException("Microsoft didn't accept the sign-in. It only works for an hour after rclone printed it, so do that step again.");
        }
    }

    /// <summary>Finds the sign-in in what somebody copied from rclone's output.</summary>
    public static JsonObject ParseToken(string text)
    {
        // Some versions print it as Base64, inside other settings.
        var encoded = Base64Text().Match(text);
        if (!text.Contains('{') && encoded.Success)
        {
            string value = BrokenLine().Replace(encoded.Value, "").TrimEnd('=');
            try
            {
                text = Encoding.UTF8.GetString(Convert.FromBase64String(value.PadRight((value.Length + 3) / 4 * 4, '=')));
            }
            catch (FormatException)
            {
                // Reported below.
            }
        }
        try
        {
            int start = text.IndexOf('{'), end = text.LastIndexOf('}');
            // A console may have put line breaks into it.
            var json = start >= 0 && end > start ? JsonNode.Parse(BrokenLine().Replace(text[start..(end + 1)], "")) as JsonObject : null;
            if (json?["token"] is JsonValue inner)
                json = JsonNode.Parse((string)inner!) as JsonObject;
            if ((string?)json?["access_token"] is { Length: > 0 } && (string?)json["refresh_token"] is { Length: > 0 })
                return json;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            // Reported below.
        }
        throw new ArgumentException("That isn't what rclone prints after signing in. Copy everything between the two arrows.");
    }

    /// <summary>Returns a password in the form that rclone's settings need. It keeps nobody out who can read them.</summary>
    private async Task<string> ObscureAsync(string password, CancellationToken cancellationToken) =>
        (await runner.RunAsync("rclone", ["obscure", "-"], cancellationToken: cancellationToken, standardInput: password))
            .EnsureSuccess("Storing the password").StandardOutput.Trim();

    private async Task ForgetSectionAsync(string id) =>
        (await runner.RunAsync("rclone", ["config", "delete", id, "--config", RclonePath])).EnsureSuccess("Removing the login");

    /// <summary>Makes the recovery password and the key for other machines, if they aren't there yet.</summary>
    private async Task PrepareAsync(CancellationToken cancellationToken)
    {
        // Others keep settings beside it that everybody may read.
        RootFile.MakeFolder(Path.GetDirectoryName(Folder)!, everybodyReads: true);
        RootFile.MakeFolder(Folder);
        if (!File.Exists(PasswordPath))
            RootFile.Write(PasswordPath, string.Join('-', RandomNumberGenerator.GetString(PasswordCharacters, 25).Chunk(5).Select(c => new string(c))) + "\n");
        if (!File.Exists($"{KeyPath}.pub"))
            (await runner.RunAsync("ssh-keygen", ["-q", "-t", "ed25519", "-N", "", "-C", $"backup-{Environment.MachineName}", "-f", KeyPath], cancellationToken: cancellationToken))
                .EnsureSuccess("Making a key");
    }

    /// <summary>Stores the settings, and brings the timer and the report in line with them.</summary>
    private async Task SaveAsync(Settings settings, CancellationToken cancellationToken)
    {
        WriteJson(SettingsPath, settings);

        var report = BackupReport.Read();
        bool scheduled = settings.Plan.Scheduled && settings.Destinations.Count > 0;
        new BackupReport(scheduled, settings.Destinations.Select(d => report.Results.FirstOrDefault(r => r.Id == d.Id)
            ?? new BackupResult(d.Id, d.Name, DateTimeOffset.Now)).ToList()).Write();

        string timePath = $"{TimerFolder}/time.conf";
        // The first, empty one removes the time that comes with the package.
        string time = $"[Timer]\nOnCalendar=\nOnCalendar=*-*-* {settings.Plan.Time}:00\n";
        if (scheduled == File.Exists(timePath) && (!scheduled || File.ReadAllText(timePath) == time))
            return;
        if (scheduled)
            RootFile.Write(timePath, time, everybodyReads: true);
        else
            File.Delete(timePath);
        (await runner.RunAsync("systemctl", ["daemon-reload"], cancellationToken: cancellationToken)).EnsureSuccess("Setting the time");
        (await runner.RunAsync("systemctl", scheduled ? ["enable", $"{ServiceName}.timer"] : ["disable", "--now", $"{ServiceName}.timer"], cancellationToken: cancellationToken))
            .EnsureSuccess("Setting the time");
        if (scheduled)
            (await runner.RunAsync("systemctl", ["restart", $"{ServiceName}.timer"], cancellationToken: cancellationToken)).EnsureSuccess("Setting the time");
    }

    private static void UpdateReport(BackupDestination destination, Func<BackupResult, BackupResult> change)
    {
        var report = BackupReport.Read();
        var results = report.Results.ToList();
        // Kept in the same order, because people refer to them by number.
        int index = results.FindIndex(r => r.Id == destination.Id);
        if (index < 0)
        {
            index = results.Count;
            results.Add(new BackupResult(destination.Id, destination.Name, DateTimeOffset.Now));
        }
        results[index] = change(results[index]);
        (report with { Results = results }).Write();
    }

    private static void ClearExport()
    {
        if (Directory.Exists(ExportFolder))
            Directory.Delete(ExportFolder, recursive: true);
    }

    private async Task<bool> IsActiveAsync(string unit, CancellationToken cancellationToken) =>
        (await runner.RunAsync("systemctl", ["is-active", $"{unit}.service"], cancellationToken: cancellationToken)).StandardOutput.Trim() is "active" or "activating";

    private static BackupDestination Find(string id) =>
        ReadSettings().Destinations.FirstOrDefault(d => d.Id == id) ?? throw new ArgumentException("There is no such place.");

    private static string CheckSnapshot(string id) => SnapshotId().IsMatch(id) ? id : throw new ArgumentException("There is no such backup.");

    private static string CheckPath(string path) =>
        path == "" || path.StartsWith('/') && !path.Contains('\0') && !path.Split('/').Any(p => p is "." or "..")
            ? path.TrimEnd('/') : throw new ArgumentException("Enter a full path, such as /home/pi/notes.txt.");

    private static Settings ReadSettings() => ReadJson<Settings>(SettingsPath) ?? Settings.Default;

    private static T? ReadJson<T>(string path) where T : class =>
        File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllText(path)) : null;

    private static void WriteJson<T>(string path, T value) => RootFile.Write(path, JsonSerializer.Serialize(value));

    /// <summary>Like <see cref="CommandResult.EnsureSuccess"/>, but keeps only the lines that tell people something.</summary>
    private static CommandResult Ensure(CommandResult result) =>
        result.Success ? result : throw new InvalidOperationException(result.TimedOut ? "It took too long and was stopped." : Explain(result.StandardError));

    /// <summary>Turns the output of restic, rclone and ssh into one sentence.</summary>
    public static string Explain(string output)
    {
        string[] lines = output.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        foreach (var (sign, meaning) in Meanings)
        {
            if (output.Contains(sign, StringComparison.OrdinalIgnoreCase))
                return meaning;
        }
        string line = lines.LastOrDefault(l => l.StartsWith("Fatal:")) ?? lines.LastOrDefault() ?? "It failed without saying why.";
        return line.StartsWith("Fatal: ") ? HealthReader.Capitalize(line["Fatal: ".Length..]) : line;
    }

    private static readonly (string Sign, string Meaning)[] Meanings =
    [
        ("no space left on device", "There is no room left there."),
        ("Read-only file system", "The drive can only be read, not written. Check it for errors, and how it is mounted."),
        ("Permission denied (publickey", "The other machine didn't accept this machine's key. Run the command from this page there, as the same user."),
        ("Host key verification failed", "The other machine isn't the one it was before. If that is right, for example after installing it again, delete its line from /etc/dotnet-linux-utils/backup/known_hosts."),
        ("Could not resolve hostname", "There is no machine with that name."), ("no such host", "There is no machine with that name."),
        ("Connection timed out", "The other machine doesn't answer."), ("i/o timeout", "The other machine doesn't answer."),
        ("No route to host", "The other machine doesn't answer."),
        ("Connection refused", "The other machine is there, but doesn't accept such connections."),
        ("bad username or authentication information", "The user or password is wrong."), ("STATUS_LOGON_FAILURE", "The user or password is wrong."),
        ("logon is invalid", "The user or password is wrong."),
        ("share name cannot be found", "There is no share with that name."), ("network name cannot be found", "There is no share with that name."), ("STATUS_BAD_NETWORK_NAME", "There is no share with that name."),
        ("{Access Denied}", "That user can't write there. Check the rights of the share and of its folder."), ("STATUS_ACCESS_DENIED", "That user can't write there. Check the rights of the share and of its folder."),
        ("requires access rights", "That user can't write there. Check the rights of the share and of its folder."),
        ("bad_auth_token", "The key is wrong."), ("InvalidAccessKeyId", "The key is wrong."), ("SignatureDoesNotMatch", "The key is wrong."),
        ("NoSuchBucket", "There is no bucket with that name."),
        ("invalid_grant", "The sign-in has expired or was withdrawn. Remove this place and add it again."),
        ("repository is already locked", "Something else is using the backups there. Try again later."),
    ];

    /// <summary>
    /// Returns the first file that restic couldn't read, or null. Leaves out files that were deleted while it worked,
    /// which is normal on a machine that is in use.
    /// </summary>
    public static string? FirstUnread(string output)
    {
        foreach (string line in output.Split('\n').Where(l => l.StartsWith('{')))
        {
            // 2 is Linux's number for "no such file".
            if (line.Contains("\"Err\":2}") || line.Contains("no such file or directory"))
                continue;
            try
            {
                if ((string?)JsonNode.Parse(line)?["item"] is { Length: > 0 } item)
                    return item;
            }
            catch (JsonException)
            {
                // Something else that happens to look like it.
            }
        }
        return null;
    }

    [GeneratedRegex(@"^[0-9a-f]{8,64}\z")]
    private static partial Regex SnapshotId();

    [GeneratedRegex(@"[*?\[\]\\]")]
    private static partial Regex PatternCharacter();

    [GeneratedRegex(@"[A-Za-z0-9+/][A-Za-z0-9+/\r\n]{40,}=*")]
    private static partial Regex Base64Text();

    [GeneratedRegex(@"[\r\n]+")]
    private static partial Regex BrokenLine();
}
