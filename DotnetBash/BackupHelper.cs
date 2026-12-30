using System.Runtime.Versioning;

namespace DotnetBash;

public enum BackupAction
{
    Status, PlanSet, DestinationAdd, DestinationRemove, Run,
    PasswordShow, PasswordSaved, PasswordSet,
    Snapshots, Browse, Restore
}

/// <param name="Id">The destination.</param>
/// <param name="Snapshot">The backup there.</param>
/// <param name="Path">What is wanted from it, or empty for everything.</param>
public sealed record BackupRequest(
    string AdminTicket, BackupAction Action, BackupPlan? Plan = null, NewBackupDestination? Destination = null,
    string? Id = null, string? Snapshot = null, string? Path = null, string? Password = null)
{
    // Keeps the passwords and ticket out of anything that prints a request.
    public override string ToString() => $"{Action}";
}

/// <param name="Password">Only for <see cref="BackupAction.PasswordShow"/>.</param>
/// <param name="Cut">Whether there are more entries than are shown.</param>
public sealed record BackupReply(
    bool Done, string? Problem = null, string? Text = null, BackupOverview? Overview = null, string? Password = null,
    IReadOnlyList<BackupSnapshot>? Snapshots = null, IReadOnlyList<BackupEntry>? Entries = null, bool Cut = false) : IHelperReply
{
    public override string ToString() => $"{Done}";
}

/// <summary>
/// Lets a program without any rights manage the backups for an admin who logged in. A helper that runs as root does it.
/// </summary>
public static class BackupHelper
{
    private const string SocketPath = "/run/webdevkit-backup.sock";
    private const int MaxEntries = 2000;

    /// <summary>Asks the helper. For the program without rights.</summary>
    public static Task<BackupReply> AskAsync(BackupRequest request, CancellationToken cancellationToken = default) =>
        HelperSocket.AskAsync<BackupRequest, BackupReply>(SocketPath, request, TimeSpan.FromMinutes(10), cancellationToken);

    /// <summary>Handles one request. For the helper, which runs as root.</summary>
    /// <param name="audit">Records who did what in the system log.</param>
    [SupportedOSPlatform("linux")]
    public static async Task AnswerAsync(Stream input, Stream output, ICommandRunner runner, Action<string> audit)
    {
        var request = await HelperSocket.ReadRequestAsync<BackupRequest>(input);
        await HelperSocket.ReplyAsync(output, request is { AdminTicket: string }
            ? await HandleAsync(request, runner, audit)
            : new BackupReply(false, "That request makes no sense."));
    }

    [SupportedOSPlatform("linux")]
    private static async Task<BackupReply> HandleAsync(BackupRequest request, ICommandRunner runner, Action<string> audit)
    {
        string? admin = await AdminTicket.CheckAdminAsync(request.AdminTicket, runner);
        if (admin is null)
        {
            audit("Refused: not a valid admin login");
            return new BackupReply(false, "Your admin login is no longer valid. Log out and in again.");
        }

        void Record(string what) => audit($"{admin} {what}");
        var backups = new BackupManager(runner);
        string id = request.Id ?? "", snapshot = request.Snapshot ?? "", path = request.Path ?? "";
        try
        {
            switch (request.Action)
            {
                case BackupAction.Status:
                    return new BackupReply(true, Overview: await backups.GetOverviewAsync());
                case BackupAction.PlanSet when request.Plan is { Folders: { } folders, Time: not null } plan && folders.All(f => f is not null):
                    Record("changes what is backed up and when");
                    await backups.SetPlanAsync(plan);
                    return new BackupReply(true);
                case BackupAction.DestinationAdd when request.Destination is
                    { Folder: not null, Address: not null, User: not null, Share: not null, Secret: not null, ClientId: not null, ClientSecret: not null } entered:
                    Record($"adds a place for backups ({entered.Place})");
                    return new BackupReply(true, Text: await backups.AddDestinationAsync(entered)
                        ? "It works, and there are earlier backups in it. You can get files back from them below."
                        : "It works. The first backup there takes the longest. Later ones only add what changed.");
                case BackupAction.DestinationRemove:
                    Record("removes a place for backups");
                    await backups.RemoveDestinationAsync(id);
                    return new BackupReply(true);
                case BackupAction.Run:
                    Record("starts a backup");
                    await backups.StartAsync();
                    return new BackupReply(true);

                case BackupAction.PasswordShow:
                    Record("looks at the recovery password");
                    return new BackupReply(true, Password: await backups.GetPasswordAsync());
                case BackupAction.PasswordSaved:
                    await backups.SetPasswordSavedAsync();
                    return new BackupReply(true);
                case BackupAction.PasswordSet:
                    Record("changes the recovery password");
                    await backups.SetPasswordAsync(request.Password ?? "");
                    return new BackupReply(true);

                case BackupAction.Snapshots:
                    return new BackupReply(true, Snapshots: await backups.GetSnapshotsAsync(id));
                case BackupAction.Browse:
                    var entries = await backups.BrowseAsync(id, snapshot, path);
                    return new BackupReply(true, Entries: entries.Take(MaxEntries).ToList(), Cut: entries.Count > MaxEntries);
                case BackupAction.Restore:
                    Record("brings back files from a backup");
                    return new BackupReply(true, Text: $"The files are on their way to {await backups.StartRestoreAsync(id, snapshot, path)}.");

                default:
                    return new BackupReply(false, "That request makes no sense.");
            }
        }
        catch (Exception ex) when (ex is CommandFailedException or ArgumentException or InvalidOperationException
            or IOException or UnauthorizedAccessException)
        {
            audit($"Failed: {ex.Message}");
            return new BackupReply(false, ex.Message);
        }
    }
}
