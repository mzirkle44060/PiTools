using DotnetBash;
using Microsoft.Extensions.Configuration;

public static class AlertModule
{
    public static async Task<int> ProcessModuleCommandAsync(IConfiguration config, string[] args)
    {
        switch (args)
        {
            case []:
                var report = AlertReport.Read();
                // Not through the console buffer, which gives some characters a meaning.
                Console.WriteLine(report.Check(DateTimeOffset.Now)?.Value ?? "Off. Turn them on on the Alerts page of the web app: webdevkit");
                foreach (var trouble in report.Troubles)
                    Console.WriteLine($"  Told about: {trouble.Name}. {trouble.Value}");
                return report.Problem is null ? 0 : 1;

            case ["check"]:
                if (!Environment.IsPrivilegedProcess)
                {
                    Console.Error.WriteLine("This needs administrator rights. Use: sudo alerts check");
                    return 1;
                }
                if (!AlertReport.Read().On)
                {
                    Console.WriteLine("Alerts are off. Turn them on on the Alerts page of the web app: webdevkit");
                    return 1;
                }
                Console.WriteLine("Checking. If there is news, this takes a minute, to be sure of it...");
                bool sent = await new AlertManager(new BashExecutor(), ServicesModule.ConfiguredNames(config)).RunAsync(TimeSpan.FromMinutes(1), Console.WriteLine);
                Console.WriteLine("Done.");
                return sent ? 0 : 1;

            default:
                ConsoleBuffer.WriteBufferLine("Alerts Usage:");
                ConsoleBuffer.WriteBufferLine("alerts: Show whether emails are sent, and what they told about");
                ConsoleBuffer.WriteBufferLine("sudo alerts check: Check now instead of within 5 minutes, and send an email if there is news");
                ConsoleBuffer.WriteBufferLine("-h, --help: Display this help message");
                ConsoleBuffer.WriteBufferLine("Set them up on the Alerts page of the web app.");
                return args is ["--help"] ? 0 : 1;
        }
    }
}
