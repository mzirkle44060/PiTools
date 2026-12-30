using DotnetBash;

namespace DotnetLinuxWeb.Machine;

/// <summary>Manages the backups, for admins.</summary>
public interface IBackupControl
{
    Task<BackupReply> AskAsync(BackupRequest request, CancellationToken cancellationToken);
}

public sealed class SystemBackupControl : IBackupControl
{
    public Task<BackupReply> AskAsync(BackupRequest request, CancellationToken cancellationToken) =>
        BackupHelper.AskAsync(request, cancellationToken);
}

/// <summary>
/// Made-up backups, for developing on Windows. Program.cs never uses them on Linux or outside development.
/// </summary>
public sealed class SampleBackupControl : IBackupControl
{
    private BackupPlan _plan = BackupPlan.Default;
    private List<BackupDestination> _destinations = [new("backup00000001", BackupPlace.Drive, "pi-backup/pi", "", "", "/mnt/usb")];
    private bool _saved;
    private DateTimeOffset _last = DateTimeOffset.Now.AddHours(-9);

    public async Task<BackupReply> AskAsync(BackupRequest request, CancellationToken cancellationToken)
    {
        await Task.Delay(400, cancellationToken);
        switch (request.Action)
        {
            case BackupAction.Status:
                var results = _destinations.Select(d => new BackupResult(d.Id, d.Name, _last, _last, _last, _last, Files: 18244, Bytes: 4_100_000_000, NewBytes: 61_000_000)).ToList();
                return new BackupReply(true, Overview: new BackupOverview(_plan, [.. _destinations], new BackupReport(_plan.Scheduled, results),
                    [new("/mnt/usb", 91_000_000_000, 128_000_000_000)], [new("MongoDB", null), new("InfluxDB", null)],
                    "ssh-ed25519 AAAAexample backup-pi", _saved, false, false, null));
            case BackupAction.PlanSet:
                _plan = request.Plan!;
                break;
            case BackupAction.DestinationAdd:
                var entered = request.Destination!;
                _destinations.Add(new($"backup{_destinations.Count + 1:D8}", entered.Place, entered.Folder, entered.Address, entered.User, entered.Share));
                return new BackupReply(true, Text: "It works.");
            case BackupAction.DestinationRemove:
                _destinations = _destinations.Where(d => d.Id != request.Id).ToList();
                break;
            case BackupAction.Run:
                _last = DateTimeOffset.Now;
                break;
            case BackupAction.PasswordShow:
                return new BackupReply(true, Password: "K7QF9-EXAMP-LE234-56789-ABCDE");
            case BackupAction.PasswordSaved or BackupAction.PasswordSet:
                _saved = true;
                break;
            case BackupAction.Snapshots:
                return new BackupReply(true, Snapshots: [.. Enumerable.Range(0, 5).Select(i => new BackupSnapshot($"a1b2c3d{i}", _last.AddDays(-i), "pi", ["/etc", "/home"]))]);
            case BackupAction.Browse:
                return new BackupReply(true, Entries: request.Path is null or ""
                    ? [new("etc", "/etc", true, 0, _last), new("home", "/home", true, 0, _last)]
                    : [new("documents", $"{request.Path}/documents", true, 0, _last), new("notes.txt", $"{request.Path}/notes.txt", false, 5120, _last)]);
            case BackupAction.Restore:
                return new BackupReply(true, Text: "The files are on their way to /var/restored/2026-01-01_0300.");
        }
        return new BackupReply(true);
    }
}
