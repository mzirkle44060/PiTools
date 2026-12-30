using System.Globalization;
using DotnetBash;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Primitives;

namespace DotnetLinuxWeb.Machine;

/// <summary>What somebody chose on the Logs page. It is in the page's address, so that "back" and bookmarks work.</summary>
/// <param name="Time">The name of one of <see cref="Times"/>, or "custom".</param>
public sealed record LogFilter(string Time = LogFilter.Usual, DateTimeOffset? From = null, DateTimeOffset? To = null)
{
    public const string Usual = "1d", Custom = "custom", ThisRun = "run", LastRun = "last-run", All = "all";

    public static readonly (string Name, string Title, TimeSpan? Length)[] Times =
    [
        ("15m", "Last 15 minutes", TimeSpan.FromMinutes(15)), ("1h", "Last hour", TimeSpan.FromHours(1)), ("6h", "Last 6 hours", TimeSpan.FromHours(6)),
        (Usual, "Last day", TimeSpan.FromDays(1)), ("7d", "Last 7 days", TimeSpan.FromDays(7)), ("30d", "Last 30 days", TimeSpan.FromDays(30)),
        (ThisRun, "Since the last start", null), (LastRun, "Before the last restart", null), (All, "Everything", null)
    ];

    public string Text { get; init; } = "";
    public string Program { get; init; } = "";
    public string Unit { get; init; } = "";
    public IReadOnlyList<LogKind> Kinds { get; init; } = [];
    public IReadOnlyList<string> Hidden { get; init; } = [];
    public LogOrder Order { get; init; } = LogOrder.Newest;
    public bool Grouped { get; init; }

    public bool Narrowed => Text != "" || Program != "" || Unit != "" || Kinds.Count > 0 || Hidden.Count > 0;

    public LogQuery ToQuery(int limit)
    {
        var length = Times.FirstOrDefault(t => t.Name == Time).Length;
        return new LogQuery(
            Time == Custom ? From : length is { } l ? DateTimeOffset.Now - l : null, Time == Custom ? To : null,
            Time switch { ThisRun => 0, LastRun => -1, _ => null },
            Kinds, Program, Unit, Hidden, Text, Order, Grouped, limit);
    }

    /// <param name="page">Such as "logs".</param>
    public string ToAddress(string page)
    {
        var values = new List<KeyValuePair<string, StringValues>>();
        void Add(string name, string value, bool usual) { if (!usual) values.Add(new(name, value)); }
        Add("time", Time, Time == Usual);
        if (Time == Custom)
        {
            Add("from", $"{From?.ToUnixTimeSeconds()}", From is null);
            Add("to", $"{To?.ToUnixTimeSeconds()}", To is null);
        }
        Add("text", Text, Text == "");
        Add("program", Program, Program == "");
        Add("unit", Unit, Unit == "");
        Add("kinds", string.Join('.', Kinds).ToLowerInvariant(), Kinds.Count == 0);
        foreach (string hidden in Hidden)
            Add("hide", hidden, false);
        Add("order", $"{Order}".ToLowerInvariant(), Order == LogOrder.Newest);
        Add("view", "groups", !Grouped);
        return QueryHelpers.AddQueryString(page, values);
    }

    /// <summary>Reads an address. Leaves out what makes no sense, because people can change it.</summary>
    /// <param name="query">The part after the question mark.</param>
    public static LogFilter Parse(string query)
    {
        var values = QueryHelpers.ParseQuery(query);
        string Get(string name) => values.TryGetValue(name, out var value) ? $"{value[0]}".Trim() : "";
        DateTimeOffset? Moment(string name) => long.TryParse(Get(name), CultureInfo.InvariantCulture, out long seconds) && seconds is > 0 and < 32503680000
            ? DateTimeOffset.FromUnixTimeSeconds(seconds) : null;

        string time = Get("time");
        bool custom = time == Custom && (Moment("from") ?? Moment("to")) is not null;
        bool grouped = Get("view") == "groups";
        var order = Enum.TryParse<LogOrder>(Get("order"), ignoreCase: true, out var known) && Enum.IsDefined(known) ? known : LogOrder.Newest;
        return new LogFilter(custom ? Custom : Times.Any(t => t.Name == time) ? time : Usual, custom ? Moment("from") : null, custom ? Moment("to") : null)
        {
            Text = Get("text"), Program = Get("program"), Unit = Get("unit"), Grouped = grouped,
            Kinds = Get("kinds").Split('.').Select(k => Enum.TryParse<LogKind>(k, ignoreCase: true, out var kind) && Enum.IsDefined(kind) ? kind : (LogKind?)null)
                .OfType<LogKind>().Distinct().Order().ToList(),
            Hidden = values.TryGetValue("hide", out var hidden) ? hidden.OfType<string>().Where(h => h != "").Distinct().Take(50).ToList() : [],
            // Only groups have a count.
            Order = order == LogOrder.Count && !grouped ? LogOrder.Newest : order
        };
    }
}
