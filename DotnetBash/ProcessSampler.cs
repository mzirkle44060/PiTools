using System.Globalization;

namespace DotnetBash;

/// <param name="Name">The service it belongs to, or else the program's own name.</param>
/// <param name="CpuPercent">How much of the whole machine's processor time it uses now.</param>
public sealed record ProcessUse(int Id, int ParentId, string Name, bool Zombie, double CpuPercent);

/// <summary>Measures what each process is doing right now.</summary>
public static class ProcessSampler
{
    private static readonly TimeSpan SampleTime = TimeSpan.FromMilliseconds(500);

    private sealed record Reading(int ParentId, string Program, bool Zombie, long Ticks, long Started);

    public static async Task<IReadOnlyList<ProcessUse>> SampleAsync(CancellationToken cancellationToken = default)
    {
        var before = ReadAll();
        long start = TimeProvider.System.GetTimestamp();
        await Task.Delay(SampleTime, cancellationToken);
        var after = ReadAll();
        double seconds = TimeProvider.System.GetElapsedTime(start).TotalSeconds;

        // Linux always counts processor time in hundredths of a second here.
        return after.Select(p =>
        {
            // Another process can have got the same id in the meantime.
            long used = before.TryGetValue(p.Key, out var earlier) && earlier.Started == p.Value.Started
                ? p.Value.Ticks - earlier.Ticks : 0;
            return new ProcessUse(p.Key, p.Value.ParentId, used > 0 ? ServiceOf(p.Key) ?? p.Value.Program : p.Value.Program,
                p.Value.Zombie, used / seconds / Environment.ProcessorCount);
        }).ToList();
    }

    /// <summary>Returns the service or program that uses the most, counting all its processes, or null if nothing does.</summary>
    public static (string Name, double CpuPercent)? Busiest(IReadOnlyList<ProcessUse> processes) =>
        processes.Where(p => p.CpuPercent > 0).GroupBy(p => p.Name).Select(g => (Name: g.Key, CpuPercent: g.Sum(p => p.CpuPercent)))
            .OrderByDescending(g => g.CpuPercent).Cast<(string, double)?>().FirstOrDefault();

    private static Dictionary<int, Reading> ReadAll()
    {
        var readings = new Dictionary<int, Reading>();
        foreach (string folder in Directory.EnumerateDirectories("/proc"))
        {
            if (!int.TryParse(Path.GetFileName(folder.AsSpan()), NumberStyles.None, CultureInfo.InvariantCulture, out int id))
                continue;
            try
            {
                if (Parse(File.ReadAllText($"{folder}/stat")) is { } reading)
                    readings[id] = reading;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // It ended in the meantime.
            }
        }
        return readings;
    }

    /// <summary>Parses /proc/id/stat, such as "12 (some name) S 1 ...". The name can hold spaces and brackets.</summary>
    private static Reading? Parse(string stat)
    {
        int open = stat.IndexOf('('), close = stat.LastIndexOf(')');
        if (open < 0 || close < open)
            return null;
        // Counts from the third field, the state.
        string[] fields = stat[(close + 2)..].Split(' ');
        return fields.Length < 20 ? null
            : new Reading(int.Parse(fields[1]), stat[(open + 1)..close], fields[0] == "Z", long.Parse(fields[11]) + long.Parse(fields[12]), long.Parse(fields[19]));
    }

    private static string? ServiceOf(int id)
    {
        try
        {
            // For example "0::/system.slice/mongod.service".
            string unit = File.ReadAllText($"/proc/{id}/cgroup").Trim().Split('/')[^1];
            // user@1000.service holds everything that a person runs, so there the program says more.
            return unit.EndsWith(".service") && !unit.StartsWith("user@") ? unit[..^".service".Length] : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
