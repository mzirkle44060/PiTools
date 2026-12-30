using DotnetBash;

public static class PiModule
{
    public static async Task<int> ProcessModuleCommandAsync(string[] args)
    {
        if (args is not [])
        {
            ConsoleBuffer.WriteBufferLine("Pis Usage:");
            ConsoleBuffer.WriteBufferLine("sudo pis: Show how your other Pis are doing");
            ConsoleBuffer.WriteBufferLine("-h, --help: Display this help message");
            ConsoleBuffer.WriteBufferLine("Add them on the All my Pis page of the web app.");
            return args is ["--help"] ? 0 : 1;
        }
        // Only root can read the codes of the others.
        if (!Environment.IsPrivilegedProcess)
        {
            Console.Error.WriteLine("This needs administrator rights. Use: sudo pis");
            return 1;
        }

        var others = await new PiNetwork(new BashExecutor()).GetOthersAsync();
        if (others.Count == 0)
            Console.WriteLine("There are no others yet. Add them on the All my Pis page of the web app: webdevkit");
        foreach (var (pi, report, problem) in others)
        {
            // Not through the console buffer, which gives some characters a meaning.
            Console.WriteLine(report is null ? $"{pi.Name} ({pi.Address}): {problem}"
                : $"{report.Name} ({pi.Address}): up {HealthReader.FormatDuration(report.Uptime)}, version {report.Version}");
            foreach (var check in report?.Checks.Where(c => c.Level != HealthLevel.Ok) ?? [])
                Console.WriteLine($"  {(check.Level == HealthLevel.Problem ? "PROBLEM" : "WARNING")}  {check.Name}  {check.Value}");
        }
        return others.Any(o => o.Report is null || o.Report.Checks.Any(c => c.Level == HealthLevel.Problem)) ? 1 : 0;
    }
}
