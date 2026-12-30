using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DotnetBash;

/// <summary>How bad it is. The system log has eight levels, which are more than most people want to tell apart.</summary>
public enum LogKind { Error, Warning, Info, Debug }

public enum LogOrder { Newest, Oldest, Kind, Program, Count }

/// <summary>What to look for in the system log.</summary>
/// <param name="Run">0 for what happened since this machine started, -1 for the time before that, or null for all of it.</param>
/// <param name="Kinds">Only these, or all if empty.</param>
/// <param name="Unit">A service, such as "ssh". Includes what systemd says about it.</param>
/// <param name="Hidden">Programs to leave out.</param>
/// <param name="Text">A part of the message in any case, or a regular expression if it is between slashes.</param>
/// <param name="Grouped">Counts messages that only differ in their numbers, instead of listing each.</param>
public sealed record LogQuery(
    DateTimeOffset? From = null, DateTimeOffset? To = null, int? Run = null, IReadOnlyList<LogKind>? Kinds = null,
    string? Program = null, string? Unit = null, IReadOnlyList<string>? Hidden = null, string? Text = null,
    LogOrder Order = LogOrder.Newest, bool Grouped = false, int Limit = 200)
{
    public const int MaxLimit = 5000;

    /// <summary>The expression to search for, or null.</summary>
    public string? Expression => string.IsNullOrWhiteSpace(Text) ? null
        : Text is ['/', .. { Length: > 0 } inner, '/'] ? inner : string.Concat(Text.Trim().Select(c => char.IsAscii(c) && !char.IsLetterOrDigit(c) ? $"\\{c}" : $"{c}"));

    internal bool TakesProgram(LogEntry entry) =>
        (string.IsNullOrEmpty(Program) || entry.Program == Program) && (Hidden is null || !Hidden.Contains(entry.Program))
        && (string.IsNullOrEmpty(Unit) || entry.Unit == LogReader.UnitName(Unit));

    internal bool TakesKind(LogEntry entry) => Kinds is null or [] || Kinds.Contains(entry.Kind);
}

/// <param name="Microseconds">When, since 1970.</param>
/// <param name="Priority">From 0, the worst, to 7.</param>
/// <param name="Unit">Which service it is about, if any, such as "ssh.service".</param>
/// <param name="Cursor">Finds this entry again.</param>
public sealed record LogEntry(long Microseconds, int Priority, string Program, string Message, string? Unit, int? Process, string Cursor)
{
    public DateTimeOffset Time => DateTimeOffset.UnixEpoch.AddMicroseconds(Microseconds);

    public LogKind Kind => Priority switch { <= 3 => LogKind.Error, 4 => LogKind.Warning, 7 => LogKind.Debug, _ => LogKind.Info };
}

/// <summary>Messages that only differ in their numbers.</summary>
/// <param name="Last">The newest of them.</param>
public sealed record LogGroup(int Count, long FirstMicroseconds, LogEntry Last)
{
    public DateTimeOffset First => DateTimeOffset.UnixEpoch.AddMicroseconds(FirstMicroseconds);
}

/// <summary>A part of the time, and how much was logged in it.</summary>
public sealed record LogBar(DateTimeOffset From, int Errors, int Warnings, int Others);

public sealed record LogProgram(string Name, int Count);

/// <param name="Total">How many there are, of which <paramref name="Entries"/> or <paramref name="Groups"/> are only the first.</param>
/// <param name="Kinds">How many of each kind there are, whatever kinds were asked for.</param>
/// <param name="Programs">The same for programs.</param>
/// <param name="BarSeconds">How long each bar is.</param>
/// <param name="StoppedAt">How far it came, if there was too much to read all of it.</param>
public sealed record LogResult(
    IReadOnlyList<LogEntry> Entries, IReadOnlyList<LogGroup> Groups, int Total, IReadOnlyList<int> Kinds,
    IReadOnlyList<LogProgram> Programs, IReadOnlyList<LogBar> Bars, int BarSeconds, DateTimeOffset? StoppedAt);

/// <summary>Searches the system log, and counts what is in it.</summary>
public sealed partial class LogReader(ICommandRunner runner)
{
    private const int MaxLines = 400_000;
    private const int MaxMessage = 4000;
    private const string Fields = "MESSAGE,PRIORITY,SYSLOG_IDENTIFIER,_COMM,_SYSTEMD_UNIT,UNIT,_PID,SYSLOG_PID";

    private static readonly TimeSpan MaxTime = TimeSpan.FromSeconds(8);

    /// <exception cref="ArgumentException">The question makes no sense.</exception>
    public async Task<LogResult> ReadAsync(LogQuery query, CancellationToken cancellationToken = default)
    {
        query = Check(query);
        // Everything in that time, because the numbers next to the filters also count what the filters leave out.
        var collector = new LogCollector(query);
        var stopped = await ScanAsync(query, narrow: false, collector, cancellationToken);
        if (stopped is null || query is { Kinds: null or [], Program: null or "", Unit: null or "" })
            return collector.Finish(stopped);

        // Too much for that. The log has an index of kinds and programs, so looking for only those gets much further.
        var narrow = new LogCollector(query);
        stopped = await ScanAsync(query, narrow: true, narrow, cancellationToken);
        return narrow.Finish(stopped, countsFrom: collector);
    }

    /// <summary>Reports new entries as they come, until it is canceled.</summary>
    public async Task FollowAsync(LogQuery query, Action<LogEntry> found, CancellationToken cancellationToken)
    {
        query = Check(query with { From = null, To = null, Run = null });
        var result = await runner.ReadLinesAsync("journalctl", ["--follow", "--lines=0", .. Arguments(query, narrow: true)], line =>
        {
            if (Parse(line) is { } entry && query.TakesKind(entry) && query.TakesProgram(entry))
                found(entry);
        }, cancellationToken);
        result.EnsureSuccess("Following the log");
    }

    /// <summary>Returns everything that the log knows about one entry.</summary>
    public async Task<IReadOnlyList<KeyValuePair<string, string>>> GetDetailsAsync(string cursor, CancellationToken cancellationToken = default)
    {
        if (!Cursor().IsMatch(cursor))
            throw new ArgumentException("That entry isn't in the log.");
        var result = await runner.RunAsync("journalctl", ["--output=json", "--all", "--no-pager", "--lines=1", $"--cursor={cursor}"], cancellationToken: cancellationToken);
        string line = result.EnsureSuccess("Reading the entry").StandardOutput.Split('\n')[0];
        // It gives the nearest one if this one was thrown away to make room.
        if (line == "" || ParseFields(line) is not { } fields || fields.GetValueOrDefault("__CURSOR") != cursor)
            throw new ArgumentException("That entry isn't in the log any more.");
        return fields.Where(f => f.Key is not ("MESSAGE" or "__CURSOR" or "__SEQNUM_ID")).OrderBy(f => f.Key.TrimStart('_'), StringComparer.Ordinal).ToList();
    }

    internal static string UnitName(string name) => name.Contains('.') ? name : $"{name}.service";

    private static LogQuery Check(LogQuery query)
    {
        if (query.Text?.Length > 500 || query.Program?.Length > 200 || query.Unit?.Length > 200 || query.Hidden?.Count > 50)
            throw new ArgumentException("That is too long to search for.");
        if (string.Concat([query.Text, query.Program, query.Unit]).Any(char.IsControl))
            throw new ArgumentException("That can't be in the log.");
        if (query.Run is not (null or 0 or -1))
            throw new ArgumentException("That request makes no sense.");
        return query with { Limit = Math.Clamp(query.Limit, 1, LogQuery.MaxLimit) };
    }

    /// <summary>Returns how far it came, or null if it read all of it.</summary>
    private async Task<DateTimeOffset?> ScanAsync(LogQuery query, bool narrow, LogCollector collector, CancellationToken cancellationToken)
    {
        using var enough = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        enough.CancelAfter(MaxTime);
        List<string> arguments = ["--no-pager", .. Arguments(query, narrow)];
        if (query.Order != LogOrder.Oldest)
            arguments.Insert(0, "--reverse");
        if (query.From is { } from)
            arguments.Add($"--since=@{from.ToUnixTimeSeconds()}");
        // The whole last second counts too.
        if (query.To is { } to)
            arguments.Add($"--until=@{to.ToUnixTimeSeconds() + 1}");
        if (query.Run is { } run)
            arguments.Add($"--boot={run.ToString(CultureInfo.InvariantCulture)}");

        int lines = 0;
        LogEntry? last = null;
        CommandResult result;
        try
        {
            result = await runner.ReadLinesAsync("journalctl", arguments, line =>
            {
                if (Parse(line) is not { } entry)
                    return;
                last = entry;
                collector.Add(entry);
                if (++lines == MaxLines)
                    enough.Cancel();
            }, enough.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return last?.Time ?? query.To ?? DateTimeOffset.Now;
        }

        if (result.StandardError.Contains("pattern", StringComparison.OrdinalIgnoreCase) && query.Expression is not null)
            throw new ArgumentException("That isn't a valid regular expression.");
        if (query.Run == -1 && lines == 0)
            throw new ArgumentException("The log doesn't go back to before the last restart.");
        // It also fails if nothing was found.
        if (!result.Success && lines == 0 && result.StandardError.Trim() is not ("" or "-- No entries --"))
            result.EnsureSuccess("Reading the log");
        return null;
    }

    private static IEnumerable<string> Arguments(LogQuery query, bool narrow)
    {
        yield return "--output=json";
        yield return "--all";
        yield return "--quiet";
        yield return $"--output-fields={Fields}";
        if (query.Expression is { } expression)
        {
            yield return "--case-sensitive=no";
            yield return $"--grep={expression}";
        }
        if (!narrow)
            yield break;
        if (!string.IsNullOrEmpty(query.Unit))
            yield return $"--unit={UnitName(query.Unit)}";
        // Several values of one field mean any of them.
        if (query.Kinds is { Count: > 0 } kinds)
            foreach (int priority in Enumerable.Range(0, 8).Where(p => kinds.Contains(new LogEntry(0, p, "", "", null, null, "").Kind)))
                yield return $"PRIORITY={priority}";
        if (!string.IsNullOrEmpty(query.Program))
            yield return $"SYSLOG_IDENTIFIER={query.Program}";
    }

    internal static LogEntry? Parse(string line)
    {
        // Runs for each of up to hundreds of thousands of lines.
        string? time = null, priority = null, program = null, command = null, unit = null, systemUnit = null, process = null, sender = null;
        string message = "", cursor = "";
        try
        {
            using var document = JsonDocument.Parse(line);
            foreach (var field in document.RootElement.EnumerateObject())
            {
                switch (field.Name)
                {
                    case "__REALTIME_TIMESTAMP": time = Read(field.Value); break;
                    case "__CURSOR": cursor = Read(field.Value); break;
                    case "MESSAGE": message = Clean(Read(field.Value)); break;
                    case "PRIORITY": priority = Read(field.Value); break;
                    case "SYSLOG_IDENTIFIER": program = Clean(Read(field.Value)); break;
                    case "_COMM": command = Clean(Read(field.Value)); break;
                    case "UNIT": unit = Read(field.Value); break;
                    case "_SYSTEMD_UNIT": systemUnit = Read(field.Value); break;
                    case "_PID": process = Read(field.Value); break;
                    case "SYSLOG_PID": sender = Read(field.Value); break;
                }
            }
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return null;
        }
        if (!long.TryParse(time, out long microseconds))
            return null;
        if (message.Length > MaxMessage)
            message = message[..MaxMessage] + "…";
        return new LogEntry(microseconds, int.TryParse(priority, out int level) && level is >= 0 and <= 7 ? level : 6,
            // What systemd itself says about a service belongs to that service.
            program ?? command ?? "unknown", message, unit ?? systemUnit, int.TryParse(process ?? sender, out int id) ? id : null, cursor);
    }

    private static Dictionary<string, string>? ParseFields(string line)
    {
        try
        {
            using var document = JsonDocument.Parse(line);
            var fields = new Dictionary<string, string>();
            foreach (var property in document.RootElement.EnumerateObject())
                fields[property.Name] = Read(property.Value);
            return fields;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    // A field that isn't plain text comes as a list of its bytes, and one that is there several times as a list of texts.
    private static string Read(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString()!,
        JsonValueKind.Array when value.GetArrayLength() > 0 && value[0].ValueKind == JsonValueKind.Number =>
            Encoding.UTF8.GetString(value.EnumerateArray().Select(b => (byte)b.GetInt32()).ToArray()),
        JsonValueKind.Array => string.Join(", ", value.EnumerateArray().Select(Read)),
        _ => ""
    };

    /// <summary>Takes out colors and other characters that control a terminal.</summary>
    private static string Clean(string text) => !text.AsSpan().ContainsAnyInRange('\0', '\x1f') && !text.AsSpan().ContainsAnyInRange('\x7f', '\x9f') ? text
        : string.Concat(TerminalCode().Replace(text, "").Where(c => c is '\n' or '\t' || !char.IsControl(c))).TrimEnd();

    [GeneratedRegex(@"\x1b(\[[0-?]*[ -/]*[@-~]|\][^\a\x1b]*(\a|\x1b\\)|[@-Z\\-_])")]
    private static partial Regex TerminalCode();

    [GeneratedRegex(@"^[A-Za-z0-9=;_-]{1,400}$")]
    private static partial Regex Cursor();
}

/// <summary>Counts, groups and sorts log entries as they come in, without keeping all of them.</summary>
public sealed class LogCollector(LogQuery query)
{
    private const int MaxGroups = 5000;
    private const int MaxBars = 60;

    private static readonly int[] BarLengths = [1, 2, 5, 10, 30, 60, 120, 300, 600, 1800, 3600, 7200, 10800, 21600, 43200, 86400, 172800, 604800, 2592000];

    private readonly List<(long Time, LogKind Kind)> _found = [];
    private readonly List<LogEntry> _entries = [];
    // Its first one is the one to drop when a better one comes.
    private readonly PriorityQueue<LogEntry, LogEntry> _best = new(Comparer<LogEntry>.Create((a, b) => Compare(query.Order, b, a)));
    private readonly Dictionary<(string Program, int Priority, string Shape), LogGroup> _groups = [];
    private readonly Dictionary<string, int> _programs = [];
    private readonly int[] _kinds = new int[4];
    private long _oldest = long.MaxValue, _newest;

    /// <param name="entry">In the order of time, or its reverse.</param>
    public void Add(LogEntry entry)
    {
        _oldest = Math.Min(_oldest, entry.Microseconds);
        _newest = Math.Max(_newest, entry.Microseconds);
        bool program = query.TakesProgram(entry), kind = query.TakesKind(entry);
        if (program)
            _kinds[(int)entry.Kind]++;
        if (kind)
            _programs[entry.Program] = _programs.GetValueOrDefault(entry.Program) + 1;
        if (!program || !kind)
            return;

        _found.Add((entry.Microseconds, entry.Kind));
        if (query.Grouped)
            Group(entry);
        else if (query.Order is LogOrder.Kind or LogOrder.Program)
        {
            _best.Enqueue(entry, entry);
            if (_best.Count > query.Limit)
                _best.Dequeue();
        }
        else if (_entries.Count < query.Limit)
            _entries.Add(entry);
    }

    /// <param name="countsFrom">Counted what the filters leave out, if this one didn't get to see that.</param>
    public LogResult Finish(DateTimeOffset? stoppedAt, LogCollector? countsFrom = null)
    {
        var counts = countsFrom ?? this;
        var entries = _entries;
        if (_best.Count > 0)
            entries = _best.UnorderedItems.Select(i => i.Element).Order(Comparer<LogEntry>.Create((a, b) => Compare(query.Order, a, b))).ToList();
        var groups = _groups.Values.Order(Comparer<LogGroup>.Create((a, b) => query.Order switch
        {
            LogOrder.Count => b.Count.CompareTo(a.Count) is not 0 and var difference ? difference : Compare(LogOrder.Newest, a.Last, b.Last),
            _ => Compare(query.Order, a.Last, b.Last)
        })).Take(query.Limit).ToList();
        var (bars, length) = MakeBars();
        return new LogResult(entries, groups, query.Grouped ? _groups.Count : _found.Count, counts._kinds,
            counts._programs.OrderByDescending(p => p.Value).ThenBy(p => p.Key, StringComparer.OrdinalIgnoreCase).Take(300).Select(p => new LogProgram(p.Key, p.Value)).ToList(),
            bars, length, stoppedAt);
    }

    private void Group(LogEntry entry)
    {
        var key = (entry.Program, entry.Priority, Shape(entry.Message));
        if (_groups.TryGetValue(key, out var group))
            _groups[key] = new LogGroup(group.Count + 1, Math.Min(group.FirstMicroseconds, entry.Microseconds), entry.Microseconds > group.Last.Microseconds ? entry : group.Last);
        else if (_groups.Count < MaxGroups)
            _groups[key] = new LogGroup(1, entry.Microseconds, entry);
    }

    /// <summary>Puts # for every word with a digit in it, such as numbers, addresses and IDs.</summary>
    internal static string Shape(string message)
    {
        var shape = new StringBuilder(message.Length);
        for (int i = 0; i < message.Length;)
        {
            if (!char.IsLetterOrDigit(message[i]))
            {
                shape.Append(message[i++]);
                continue;
            }
            int start = i;
            bool digit = false;
            for (; i < message.Length && char.IsLetterOrDigit(message[i]); i++)
                digit |= char.IsAsciiDigit(message[i]);
            if (digit)
                shape.Append('#');
            else
                shape.Append(message, start, i - start);
        }
        return shape.ToString();
    }

    private static int Compare(LogOrder order, LogEntry a, LogEntry b)
    {
        int first = order switch
        {
            LogOrder.Oldest => a.Microseconds.CompareTo(b.Microseconds),
            LogOrder.Kind => a.Priority.CompareTo(b.Priority),
            LogOrder.Program => string.Compare(a.Program, b.Program, StringComparison.OrdinalIgnoreCase),
            _ => 0
        };
        return first != 0 ? first : b.Microseconds.CompareTo(a.Microseconds);
    }

    private (IReadOnlyList<LogBar>, int) MakeBars()
    {
        if (_found.Count == 0)
            return ([], 0);
        // As long as was asked for, but without the time before the log starts.
        long from = Math.Max(query.From?.ToUnixTimeSeconds() ?? 0, _oldest / 1_000_000);
        long to = Math.Max(Math.Min(query.To?.ToUnixTimeSeconds() ?? DateTimeOffset.UtcNow.ToUnixTimeSeconds(), DateTimeOffset.UtcNow.ToUnixTimeSeconds()), _newest / 1_000_000);
        if (query.Run == -1)
            to = _newest / 1_000_000;
        int length = BarLengths.FirstOrDefault(l => (to - from) / l < MaxBars - 1, BarLengths[^1]);
        // Whole hours and days where people live, not where UTC has them.
        long shift = (long)TimeZoneInfo.Local.GetUtcOffset(DateTimeOffset.FromUnixTimeSeconds(from)).TotalSeconds;
        long start = (from + shift) / length * length - shift;
        var bars = new (int Errors, int Warnings, int Others)[(to - start) / length + 1];
        foreach (var (time, kind) in _found)
        {
            ref var bar = ref bars[Math.Clamp((time / 1_000_000 - start) / length, 0, bars.Length - 1)];
            if (kind == LogKind.Error) bar.Errors++;
            else if (kind == LogKind.Warning) bar.Warnings++;
            else bar.Others++;
        }
        return (bars.Select((b, i) => new LogBar(DateTimeOffset.FromUnixTimeSeconds(start + (long)i * length), b.Errors, b.Warnings, b.Others)).ToList(), length);
    }
}
