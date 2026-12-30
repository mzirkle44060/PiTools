using System.Text.Json;

namespace DotnetBash;

/// <summary>How the last backup to one destination went.</summary>
/// <param name="Added">When the destination was set up.</param>
/// <param name="LastGood">When the newest usable backup was made, or null.</param>
/// <param name="Problem">Why the last one failed, or null.</param>
/// <param name="Note">What is missing from the last one, or null.</param>
/// <param name="Bytes">The size of everything in it.</param>
/// <param name="NewBytes">What it added.</param>
/// <param name="Checked">When the stored backups were last checked for damage.</param>
public sealed record BackupResult(
    string Id, string Name, DateTimeOffset Added, DateTimeOffset? Started = null, DateTimeOffset? Finished = null,
    DateTimeOffset? LastGood = null, string? Problem = null, string? Note = null,
    long Files = 0, long Bytes = 0, long NewBytes = 0, DateTimeOffset? Checked = null)
{
    /// <summary>Whether it was started and hasn't ended. It may also have been cut off, such as by a power cut.</summary>
    public bool Unfinished => Started is not null && (Finished is null || Finished < Started);
}

/// <summary>
/// How the backups are going. Kept in a file that everybody on this machine can read, so it holds no secrets.
/// </summary>
/// <param name="Scheduled">Whether there should be a backup every day.</param>
public sealed record BackupReport(bool Scheduled, IReadOnlyList<BackupResult> Results)
{
    internal const string Folder = "/var/lib/dotnet-linux-utils-backup";
    private const string FilePath = $"{Folder}/report.json";

    public static readonly BackupReport Empty = new(false, []);

    public static BackupReport Read()
    {
        try
        {
            return File.Exists(FilePath) && JsonSerializer.Deserialize<BackupReport>(File.ReadAllText(FilePath)) is { Results: not null } report
                ? report : Empty;
        }
        catch (JsonException)
        {
            return Empty;
        }
    }

    internal void Write() => RootFile.Write(FilePath, JsonSerializer.Serialize(this), everybodyReads: true);

    /// <summary>For <see cref="HealthReader"/>. Returns nothing if no backups are set up.</summary>
    /// <param name="running">Whether a backup is running now.</param>
    public IEnumerable<HealthCheck> Check(bool running, DateTimeOffset now)
    {
        foreach (var result in Results)
        {
            string name = $"Backup to {result.Name}";
            string last = result.LastGood is { } good ? $"The last good one was {HealthReader.FormatDuration(now - good)} ago" : "No good one was made yet";
            string? problem = result.Unfinished
                ? running ? null : "It was cut off, for example by a restart"
                : result.Problem;
            if (problem is not null)
                yield return new HealthCheck(now - (result.LastGood ?? DateTimeOffset.MinValue) < TimeSpan.FromDays(3)
                    ? HealthLevel.Warning : HealthLevel.Problem, name, $"Failed. {problem.TrimEnd('.')}. {last}.", "Try again on the Backups page, or with: sudo backup run");
            else if (Scheduled && !running && now - (result.LastGood ?? result.Added) > TimeSpan.FromHours(50))
                yield return new HealthCheck(HealthLevel.Warning, name, $"Overdue. {last}.", "See why with: services log pi-backup");
            else if (result.Note is not null)
            {
                // Usually the same for all of them, and then once is enough.
                if (Results.First(r => r.Note == result.Note) == result)
                    yield return new HealthCheck(HealthLevel.Warning, Results.Count(r => r.Note == result.Note) > 1 ? "Backups" : name, $"Done, but not everything. {result.Note}");
            }
            else if (result.LastGood is not null)
                yield return new HealthCheck(HealthLevel.Ok, name, $"{HealthReader.FormatDuration(now - result.LastGood.Value)} ago, {HealthReader.FormatSize(result.Bytes)}");
        }
    }
}
