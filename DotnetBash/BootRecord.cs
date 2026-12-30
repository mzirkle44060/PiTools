using System.Globalization;

namespace DotnetBash;

/// <param name="Clean">Whether the machine was shut down properly before it. Null if that isn't known.</param>
public sealed record Boot(DateTimeOffset Time, bool? Clean);

/// <summary>Reads what Packaging/boot-record writes down about this machine's starts.</summary>
public static class BootRecord
{
    internal const string CrashAdvice = "It crashed or lost power, unless somebody pulled the plug. Check the power supply and its cable.";

    private const string FilePath = "/var/lib/dotnet-linux-utils-boots/boots";

    public static IReadOnlyList<Boot> Read() => File.Exists(FilePath) ? Parse(File.ReadAllText(FilePath)) : [];

    /// <summary>Parses the lines of the record: a boot's id, "start" or "stop", and the time in seconds.</summary>
    public static IReadOnlyList<Boot> Parse(string text)
    {
        var boots = new List<Boot>();
        // Unknown for the first one, because nothing was recorded before it.
        bool? clean = null;
        foreach (string[] fields in text.Split('\n').Select(line => line.Split(' ')))
        {
            if (fields is not [_, var what, var seconds]
                || !long.TryParse(seconds, NumberStyles.None, CultureInfo.InvariantCulture, out long time))
                continue;
            if (what == "stop")
            {
                clean = true;
                continue;
            }
            boots.Add(new Boot(DateTimeOffset.FromUnixTimeSeconds(time), clean));
            // Stays that way if the next line is another start.
            clean = false;
        }
        return boots;
    }

    /// <summary>For <see cref="HealthReader"/>. Returns null if there were no restarts in the last day.</summary>
    public static HealthCheck? Check(IReadOnlyList<Boot> boots, DateTimeOffset now)
    {
        var recent = boots.Where(b => b.Clean is not null && now - b.Time < TimeSpan.FromDays(1)).ToList();
        if (recent.Count == 0)
            return null;
        var unclean = recent.Where(b => b.Clean == false).ToList();
        string value = $"{recent.Count} in the last 24 hours";
        if (unclean.Count == 0)
            return new HealthCheck(HealthLevel.Ok, "Restarts", $"{value}, after a normal shutdown");
        return new HealthCheck(HealthLevel.Warning, "Restarts",
            $"{value}, {(unclean.Count == recent.Count ? "" : $"{unclean.Count} ")}without a normal shutdown. Last at {unclean[^1].Time.ToLocalTime():HH:mm}",
            CrashAdvice);
    }
}
