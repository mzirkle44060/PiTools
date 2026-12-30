using System.Globalization;
using DotnetBash;

public static class HistoryModule
{
    public static int ProcessModuleCommand(string[] args)
    {
        int days = 1;
        if (args is not [] && (args is not [var text] || !int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out days)
            || days < 1 || days > HistoryStore.Kept.TotalDays))
        {
            ConsoleBuffer.WriteBufferLine("Machine History Usage:");
            ConsoleBuffer.WriteBufferLine($"machine-history [days]: Show the lowest, average and highest values of the last days, 1 to {HistoryStore.Kept.TotalDays}");
            ConsoleBuffer.WriteBufferLine("-h, --help: Display this help message");
            ConsoleBuffer.WriteBufferLine("The web app records them while it runs, and shows them as graphs on the History page.");
            return args is ["--help"] ? 0 : 1;
        }

        var minutes = new HistoryStore(HistoryStore.DefaultFolder).Read(DateTimeOffset.Now.AddDays(-days));
        if (minutes.Count == 0)
        {
            Console.WriteLine("Nothing was recorded yet. The web app does that while it runs. Turn it on with: webdevkit on");
            return 1;
        }
        Console.WriteLine($"Since {minutes[0].Time.ToLocalTime():yyyy-MM-dd HH:mm}, {minutes.Count} minutes recorded");
        Console.WriteLine();
        Console.WriteLine($"{"",-20}{"Lowest",12}{"Average",12}{"Highest",12}");
        Show("Temperature", m => m.Temperature, v => $"{v:0.0} °C");
        Show("Processor", m => m.Processor, v => $"{v:0.0}%");
        Show("Memory", m => m.Memory, v => $"{v:0.0}%");
        Show("Input voltage", m => m.Voltage, v => $"{v:0.00} V");
        Show("Disk /", m => m.Disk, v => $"{v:0.0}%");
        Show("Fan", m => m.Fan, v => $"{v:0} rpm");
        Show("Received", m => m.Received, v => $"{HealthReader.FormatSize((long)v)}/s");
        Show("Sent", m => m.Sent, v => $"{HealthReader.FormatSize((long)v)}/s");
        return 0;

        void Show(string name, Func<MachineMinute, double?> select, Func<double, FormattableString> format)
        {
            var values = minutes.Select(select).OfType<double>().ToList();
            if (values.Count > 0)
                Console.WriteLine($"{name,-20}{Text(values.Min()),12}{Text(values.Average()),12}{Text(values.Max()),12}");
            string Text(double value) => FormattableString.Invariant(format(value));
        }
    }
}
