using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DotnetBash;

public sealed record DiskSpace(string MountPoint, string Device, long TotalBytes, long FreeBytes, int PercentUsed);

public sealed record FolderSize(string Path, long Bytes);

/// <param name="PercentWorn">How much of its rated life is used. Can pass 100.</param>
/// <param name="Errors">Reads or writes that lost data.</param>
/// <param name="Warning">Whether the drive itself reports a critical problem.</param>
public sealed record DriveHealth(int? TemperatureC, int? PercentWorn, long? Errors, long? HoursOn, bool Warning);

/// <param name="Health">Null if the drive doesn't report it, as SD cards don't.</param>
public sealed record Drive(string Name, string Model, long Bytes, DriveHealth? Health);

/// <summary>Reports on disk space and drives.</summary>
public sealed partial class DiskManager(ICommandRunner runner)
{
    public async Task<IReadOnlyList<DiskSpace>> GetSpaceAsync(CancellationToken cancellationToken = default)
    {
        // Leaves out memory-backed systems and read-only images, which are always 0% or 100% full.
        string[] skipped = ["tmpfs", "devtmpfs", "squashfs", "overlay", "efivarfs", "iso9660"];
        var result = await runner.RunAsync("df",
            ["-P", "-B1", .. skipped.SelectMany(type => new[] { "-x", type })], cancellationToken: cancellationToken);

        // df fails if it can't read any one of the disks, but still lists the rest.
        var space = ParseSpace(result.StandardOutput);
        if (space.Count == 0)
            result.EnsureSuccess("Reading the disk space");
        return space;
    }

    /// <summary>Returns the largest folders directly inside a folder, on the same disk, largest first.</summary>
    public async Task<IReadOnlyList<FolderSize>> GetLargestFoldersAsync(
        string path, int count, CancellationToken cancellationToken = default)
    {
        // At the lowest priority, to stay out of the way of running services.
        var result = await runner.RunAsync("sudo",
            ["nice", "-n", "19", "ionice", "-c", "3", "du", "-x", "-B1", "--max-depth=1", "--", path],
            TimeSpan.FromMinutes(10), cancellationToken);

        // du fails if any file vanishes while it counts, but still reports the rest.
        var folders = result.StandardOutput.Split('\n')
            .Select(line => line.Split('\t', 2))
            .Where(parts => parts.Length == 2)
            .Select(parts => new FolderSize(parts[1], long.Parse(parts[0], CultureInfo.InvariantCulture)))
            .ToList();
        if (folders.Count == 0 || result.TimedOut)
            result.EnsureSuccess($"Measuring {path}");

        // The last line is the folder itself.
        return folders.SkipLast(1).OrderByDescending(f => f.Bytes).Take(count).ToList();
    }

    /// <param name="mayAskPassword">Whether sudo may stop to ask for a password. If not, health can be missing.</param>
    public async Task<IReadOnlyList<Drive>> GetDrivesAsync(
        bool mayAskPassword, CancellationToken cancellationToken = default)
    {
        var result = await runner.RunAsync("lsblk",
            ["--json", "--bytes", "--nodeps", "--output", "NAME,TYPE,MODEL,SIZE"], cancellationToken: cancellationToken);
        result.EnsureSuccess("Listing the drives");

        var drives = new List<Drive>();
        foreach (var (name, model, bytes) in ParseDrives(result.StandardOutput))
        {
            DriveHealth? health = null;
            if (name.StartsWith("nvme"))
            {
                string[] sudo = mayAskPassword ? [] : ["-n"];
                var log = await runner.RunAsync("sudo",
                    [.. sudo, "nvme", "smart-log", "--output-format=json", $"/dev/{name}"],
                    cancellationToken: cancellationToken);
                health = log.Success ? ParseHealth(log.StandardOutput) : null;
            }
            drives.Add(new Drive(name, model, bytes, health));
        }
        return drives;
    }

    public static IReadOnlyList<DiskSpace> ParseSpace(string output) =>
        SpaceLine().Matches(output)
            .Select(m => new DiskSpace(
                m.Groups["mount"].Value, m.Groups["device"].Value,
                long.Parse(m.Groups["total"].Value, CultureInfo.InvariantCulture),
                long.Parse(m.Groups["free"].Value, CultureInfo.InvariantCulture),
                int.Parse(m.Groups["percent"].Value, CultureInfo.InvariantCulture)))
            .ToList();

    public static DriveHealth? ParseHealth(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            // nvme-cli writes some numbers as text.
            long? Number(string name) =>
                root.TryGetProperty(name, out var value) && long.TryParse(value.ToString(), out long number) ? number : null;

            return new DriveHealth(
                Number("temperature") is long kelvin ? (int)kelvin - 273 : null,
                (int?)Number("percent_used"), Number("media_errors"), Number("power_on_hours"),
                Number("critical_warning") is > 0);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static List<(string Name, string Model, long Bytes)> ParseDrives(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.GetProperty("blockdevices").EnumerateArray()
            .Select(d => (
                Name: d.GetProperty("name").ToString(),
                Type: d.GetProperty("type").ToString(),
                Model: d.GetProperty("model").ToString().Trim(),
                Bytes: long.Parse(d.GetProperty("size").ToString(), CultureInfo.InvariantCulture)))
            .Where(d => d.Type == "disk" && !d.Name.StartsWith("zram") && !d.Name.StartsWith("ram"))
            .Select(d => (d.Name, d.Model, d.Bytes))
            .ToList();
    }

    [GeneratedRegex(@"^(?<device>.+?) +(?<total>\d+) +\d+ +(?<free>\d+) +(?<percent>\d+)% +(?<mount>/.*)$", RegexOptions.Multiline)]
    private static partial Regex SpaceLine();
}
