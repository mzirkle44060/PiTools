namespace DotnetLinuxWeb.Machine;

/// <summary>A stretch of time in a chart. The values are null if nothing was recorded then.</summary>
public sealed record ChartPoint(DateTimeOffset Time, double? Average, double? Low, double? High);

/// <param name="Color">A class in Chart.razor.css.</param>
public sealed record ChartSeries(string Name, string Color, IReadOnlyList<ChartPoint> Points);

/// <summary>Prepares recorded values for a chart.</summary>
public static class ChartData
{
    /// <summary>Divides the time into equal parts, and returns what the values were in each.</summary>
    public static IReadOnlyList<ChartPoint> Divide(
        IEnumerable<(DateTimeOffset Time, double? Value)> values, DateTimeOffset from, DateTimeOffset to, int parts)
    {
        var step = (to - from) / parts;
        var lists = new List<double>?[parts];
        foreach (var (time, value) in values)
        {
            int part = (int)((time - from) / step);
            if (value is double v && part >= 0 && part < parts)
                (lists[part] ??= []).Add(v);
        }
        return lists.Select((list, i) => new ChartPoint(from + step * (i + 0.5), list?.Average(), list?.Min(), list?.Max())).ToList();
    }

    /// <summary>Returns round numbers for an axis that has room for the values.</summary>
    /// <param name="least">The smallest difference between the ends, so that tiny changes don't look big.</param>
    public static IReadOnlyList<double> Ticks(double low, double high, double least)
    {
        if (high - low < least)
        {
            double middle = (low + high) / 2;
            (low, high) = (middle - least / 2, middle + least / 2);
        }
        double rough = (high - low) / 4, power = Math.Pow(10, Math.Floor(Math.Log10(rough)));
        double step = power * (new[] { 1.0, 2, 5, 10 }.First(m => m * power >= rough * 0.999));
        int first = (int)Math.Floor(low / step + 1e-9), last = (int)Math.Ceiling(high / step - 1e-9);
        return Enumerable.Range(first, last - first + 1).Select(i => Math.Round(i * step, 6)).ToList();
    }

    /// <summary>Returns round times between two others.</summary>
    public static IReadOnlyList<DateTimeOffset> Times(DateTimeOffset from, DateTimeOffset to)
    {
        double hours = (to - from).TotalHours;
        int step = new[] { 1, 3, 6, 12, 24, 48, 168, 336, 480 }.First(s => hours / s <= 6.5 || s == 480);
        var midnight = new DateTimeOffset(from.LocalDateTime.Date);
        var times = new List<DateTimeOffset>();
        for (int i = 0; ; i++)
        {
            // By the clock on the wall, which can jump an hour twice a year.
            var time = new DateTimeOffset(midnight.LocalDateTime.AddHours((long)i * step));
            if (time > to)
                return times;
            if (time >= from)
                times.Add(time);
        }
    }
}
