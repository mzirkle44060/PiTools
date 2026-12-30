using System.Globalization;
using System.Text.RegularExpressions;

namespace DotnetBash;

/// <summary>One minute of a machine. A value is null if the machine has no sensor for it.</summary>
/// <param name="Temperature">The highest, in °C.</param>
/// <param name="Processor">How busy it was on average, in percent.</param>
/// <param name="Memory">How much was in use, in percent.</param>
/// <param name="Voltage">The lowest input voltage.</param>
/// <param name="Disk">How full the system disk was, in percent.</param>
/// <param name="Fan">The fan's speed in turns per minute.</param>
/// <param name="Received">Bytes per second over all networks, on average.</param>
/// <param name="Sent">The same in the other direction.</param>
public sealed record MachineMinute(
    DateTimeOffset Time, double? Temperature, double? Processor, double? Memory, double? Voltage, double? Disk, double? Fan,
    double? Received, double? Sent);

/// <summary>Measures a machine, one minute at a time.</summary>
/// <param name="root">Where the system's files are. Only for tests.</param>
public sealed partial class MachineSampler(ICommandRunner runner, string root = "")
{
    private double? _temperature, _voltage;
    private (long Busy, long Total)? _processor;
    private (long Received, long Sent, long At)? _network;

    /// <summary>Looks at what can change quickly. For several times a minute.</summary>
    public async Task LookAsync(CancellationToken cancellationToken = default)
    {
        if (int.TryParse(Read("/sys/class/thermal/thermal_zone0/temp"), out int milliCelsius))
            _temperature = Math.Max(_temperature ?? double.MinValue, milliCelsius / 1000.0);
        var voltage = await runner.RunAsync("vcgencmd", ["pmic_read_adc", "EXT5V_V"], cancellationToken: cancellationToken);
        if (voltage.Success && HealthReader.ParseVoltage(voltage.StandardOutput) is double volts)
            _voltage = Math.Min(_voltage ?? double.MaxValue, volts);
    }

    /// <summary>Returns the minute that ended now, and starts the next one.</summary>
    public MachineMinute Finish(DateTimeOffset now)
    {
        double? busy = null, received = null, sent = null;
        if (ParseProcessor(Read("/proc/stat")) is { } processor)
        {
            if (_processor is { } before && processor.Total > before.Total)
                busy = 100.0 * (processor.Busy - before.Busy) / (processor.Total - before.Total);
            _processor = processor;
        }
        var (allReceived, allSent) = ParseNetwork(Read("/proc/net/dev"));
        long at = TimeProvider.System.GetTimestamp();
        // The counters start again when a network adapter is plugged in again.
        if (_network is { } last && allReceived >= last.Received && allSent >= last.Sent)
        {
            double seconds = TimeProvider.System.GetElapsedTime(last.At, at).TotalSeconds;
            (received, sent) = ((allReceived - last.Received) / seconds, (allSent - last.Sent) / seconds);
        }
        _network = (allReceived, allSent, at);

        var minute = new MachineMinute(now, _temperature, busy, HealthReader.ParseMemory(Read("/proc/meminfo")) is var (available, total) ? 100.0 * (total - available) / total : null,
            _voltage, ReadDisk(), ReadFan(), received, sent);
        (_temperature, _voltage) = (null, null);
        return minute;
    }

    /// <summary>Parses the first line of /proc/stat: user, nice, system, idle, iowait and so on, since the start.</summary>
    public static (long Busy, long Total)? ParseProcessor(string text)
    {
        string[] fields = text.Split('\n')[0].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (fields.Length < 9 || fields[0] != "cpu")
            return null;
        // The first eight. What comes after them is counted in user already.
        long[] times = fields[1..9].Select(f => long.Parse(f, CultureInfo.InvariantCulture)).ToArray();
        long total = times.Sum();
        return (total - times[3] - times[4], total);
    }

    /// <summary>Adds up the real network adapters in /proc/net/dev. Bridges and tunnels carry the same traffic a second time.</summary>
    public static (long Received, long Sent) ParseNetwork(string text)
    {
        long received = 0, sent = 0;
        foreach (Match line in NetworkLine().Matches(text))
        {
            string[] fields = line.Groups["values"].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (fields.Length < 9)
                continue;
            received += long.Parse(fields[0], CultureInfo.InvariantCulture);
            sent += long.Parse(fields[8], CultureInfo.InvariantCulture);
        }
        return (received, sent);
    }

    private double? ReadDisk()
    {
        try
        {
            var disk = new DriveInfo("/");
            // As df does it: without what only root can use.
            long used = disk.TotalSize - disk.TotalFreeSpace;
            return 100.0 * used / (used + disk.AvailableFreeSpace);
        }
        catch (IOException)
        {
            return null;
        }
    }

    private double? ReadFan()
    {
        string folder = $"{root}/sys/class/hwmon";
        if (!Directory.Exists(folder))
            return null;
        string? fan = Directory.EnumerateFileSystemEntries(folder).FirstOrDefault(d => File.Exists($"{d}/fan1_input"));
        return fan is not null && double.TryParse(File.ReadAllText($"{fan}/fan1_input"), CultureInfo.InvariantCulture, out double speed) ? speed : null;
    }

    private string Read(string path) => File.Exists(root + path) ? File.ReadAllText(root + path) : "";

    [GeneratedRegex(@"^ *(?:eth|en|wl|usb|ww)[^: ]*:(?<values>[ \d]+)$", RegexOptions.Multiline)]
    private static partial Regex NetworkLine();
}

/// <summary>Keeps the minutes in one small file for each day. Not in a database, so that it works on every machine.</summary>
/// <remarks>
/// They are written a few at a time, which spares SD cards. A power cut loses the last ones.
/// </remarks>
public sealed class HistoryStore(string folder)
{
    /// <summary>Where the web app keeps it.</summary>
    public const string DefaultFolder = "/var/lib/webdevkit/history";

    public static readonly TimeSpan Kept = TimeSpan.FromDays(90);

    private readonly Lock _lock = new();
    private readonly List<MachineMinute> _unsaved = [];

    public void Add(MachineMinute minute)
    {
        lock (_lock)
            _unsaved.Add(minute);
    }

    /// <summary>Writes what is new, and deletes what is too old.</summary>
    public void Save(DateTimeOffset now)
    {
        lock (_lock)
        {
            Directory.CreateDirectory(folder);
            foreach (var day in _unsaved.GroupBy(m => FileFor(m.Time)))
                File.AppendAllLines(day.Key, day.Select(Format));
            _unsaved.Clear();
            foreach (string file in Directory.EnumerateFiles(folder, "*.csv"))
            {
                if (DateOnly.TryParseExact(Path.GetFileNameWithoutExtension(file), "yyyy-MM-dd", out var date)
                    && date < DateOnly.FromDateTime((now - Kept).UtcDateTime))
                    File.Delete(file);
            }
        }
    }

    /// <summary>Returns the minutes since a time, the oldest first.</summary>
    public IReadOnlyList<MachineMinute> Read(DateTimeOffset from)
    {
        lock (_lock)
        {
            var minutes = new List<MachineMinute>();
            if (Directory.Exists(folder))
            {
                foreach (string file in Directory.EnumerateFiles(folder, "*.csv").Order(StringComparer.Ordinal)
                    .Where(f => string.CompareOrdinal(f, FileFor(from)) >= 0))
                    minutes.AddRange(File.ReadLines(file).Select(Parse).OfType<MachineMinute>().Where(m => m.Time >= from));
            }
            minutes.AddRange(_unsaved.Where(m => m.Time >= from));
            // The clock can have been set back.
            minutes.Sort((a, b) => a.Time.CompareTo(b.Time));
            return minutes;
        }
    }

    private string FileFor(DateTimeOffset time) => Path.Combine(folder, time.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ".csv");

    public static string Format(MachineMinute m) => string.Join(',', new[]
    {
        m.Time.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture), Text(m.Temperature, "0.#"), Text(m.Processor, "0.#"), Text(m.Memory, "0.#"),
        Text(m.Voltage, "0.###"), Text(m.Disk, "0.#"), Text(m.Fan, "0"), Text(m.Received, "0"), Text(m.Sent, "0")
    });

    /// <summary>Returns null for a line that a power cut left half written.</summary>
    public static MachineMinute? Parse(string line)
    {
        string[] fields = line.Split(',');
        if (fields.Length != 9 || !long.TryParse(fields[0], NumberStyles.None, CultureInfo.InvariantCulture, out long time) || time > 100_000_000_000)
            return null;
        double? Value(int i) => double.TryParse(fields[i], CultureInfo.InvariantCulture, out double value) ? value : null;
        return new MachineMinute(DateTimeOffset.FromUnixTimeSeconds(time), Value(1), Value(2), Value(3), Value(4), Value(5), Value(6), Value(7), Value(8));
    }

    private static string Text(double? value, string format) => value?.ToString(format, CultureInfo.InvariantCulture) ?? "";
}
