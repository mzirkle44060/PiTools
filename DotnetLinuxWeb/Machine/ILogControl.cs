using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using DotnetBash;

namespace DotnetLinuxWeb.Machine;

/// <summary>Searches the system log, for admins.</summary>
public interface ILogControl
{
    Task<LogReply> AskAsync(LogRequest request, CancellationToken cancellationToken);

    /// <summary>The first answer has no entry, and says whether it works.</summary>
    IAsyncEnumerable<LogReply> FollowAsync(LogRequest request, CancellationToken cancellationToken);
}

public sealed class SystemLogControl : ILogControl
{
    public Task<LogReply> AskAsync(LogRequest request, CancellationToken cancellationToken) => LogHelper.AskAsync(request, cancellationToken);

    public IAsyncEnumerable<LogReply> FollowAsync(LogRequest request, CancellationToken cancellationToken) => LogHelper.FollowAsync(request, cancellationToken);
}

/// <summary>A made-up log, for developing on Windows. Program.cs never uses it on Linux or outside development.</summary>
public sealed class SampleLogControl : ILogControl
{
    private static readonly (int Priority, string Program, string Message, string? Unit)[] Lines =
    [
        (6, "systemd", "Started ssh.service - OpenBSD Secure Shell server.", "ssh.service"), (6, "CRON", "(root) CMD (cd / && run-parts --report /etc/cron.hourly)", "cron.service"),
        (2, "kernel", "hwmon hwmon4: Undervoltage detected!", null), (6, "kernel", "hwmon hwmon4: Voltage normalised", null),
        (6, "sshd-session", "Accepted publickey for pi from 10.0.0.126 port 50512 ssh2", "ssh.service"), (4, "NetworkManager", "<warn> device (wlan0): link timed out.", "NetworkManager.service"),
        (3, "backup", "Copying to 10.0.0.20 failed:\nConnection timed out", "pi-backup.service"), (7, "avahi-daemon", "Received response from host 10.0.0.31", "avahi-daemon.service")
    ];

    private readonly List<LogEntry> _entries = Enumerable.Range(0, 4000).Select(i => Make(i, DateTimeOffset.Now.AddSeconds(-41 * i))).ToList();
    private bool _kept;

    private static LogEntry Make(int i, DateTimeOffset time)
    {
        var (priority, program, message, unit) = Lines[(i * 7 + i / 5) % Lines.Length];
        return new LogEntry(time.ToUnixTimeMilliseconds() * 1000, priority, program, message, unit, 700 + i % 9, $"s={i}");
    }

    public async Task<LogReply> AskAsync(LogRequest request, CancellationToken cancellationToken)
    {
        await Task.Delay(200, cancellationToken);
        if (request.Action == LogAction.Details)
            return new LogReply(true, Details: [new("_PID", "712"), new("_TRANSPORT", "journal"), new("PRIORITY", "6")]);
        if (request.Action is LogAction.Keep or LogAction.DoNotKeep)
        {
            _kept = request.Action == LogAction.Keep;
            return new LogReply(true);
        }
        var query = request.Query!;
        var collector = new LogCollector(query);
        try
        {
            foreach (var entry in query.Order == LogOrder.Oldest ? _entries.AsEnumerable().Reverse() : _entries)
                if ((query.From is null || entry.Time >= query.From) && (query.To is null || entry.Time <= query.To)
                    && (query.Expression is not { } text || Regex.IsMatch(entry.Message, text, RegexOptions.IgnoreCase)))
                    collector.Add(entry);
        }
        catch (RegexParseException)
        {
            return new LogReply(false, "That isn't a valid regular expression.");
        }
        return new LogReply(true, Result: collector.Finish(null), Keeping: new LogKeeping(_kept, true));
    }

    public async IAsyncEnumerable<LogReply> FollowAsync(LogRequest request, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        yield return new LogReply(true);
        for (int i = 0; ; i++)
        {
            await Task.Delay(1500, cancellationToken);
            yield return new LogReply(true, Entry: Make(i, DateTimeOffset.Now) with { Cursor = $"s=live{i}" });
        }
    }
}
