using DotnetBash;
using Microsoft.Extensions.Configuration;

public static class HealthModule
{
    public static async Task<int> ProcessModuleCommandAsync(IConfiguration config, string[] args)
    {
        if (args.Length > 0)
        {
            ConsoleBuffer.WriteBufferLine("Health Usage:");
            ConsoleBuffer.WriteBufferLine("health: Check the temperature, power, memory, disks, restarts and services");
            ConsoleBuffer.WriteBufferLine("-h, --help: Display this help message");
            ConsoleBuffer.WriteBufferLine("Exits with 1 if there is a problem, so that scripts can use it.");
            ConsoleBuffer.WriteBufferLine("The services to check are listed in /opt/dotnet-linux-utils/configuration.json");
            return args[0] == "--help" ? 0 : 1;
        }

        var checks = await new HealthReader(new BashExecutor()).CheckAsync(ServicesModule.ConfiguredNames(config));
        int problems = checks.Count(c => c.Level == HealthLevel.Problem);
        int warnings = checks.Count(c => c.Level == HealthLevel.Warning);

        string uptime = HealthReader.FormatDuration(TimeSpan.FromMilliseconds(Environment.TickCount64));
        ConsoleBuffer.WriteBuffer($"{Environment.MachineName}, up {uptime}: ");
        if (problems + warnings == 0)
            ConsoleBuffer.WriteBufferColored("all good", ConsoleColor.Green);
        else
            ConsoleBuffer.WriteBufferColored($"{Count(problems, "problem")}, {Count(warnings, "warning")}",
                problems > 0 ? ConsoleColor.Red : ConsoleColor.Yellow);
        Console.WriteLine("\n");

        int width = checks.Max(c => c.Name.Length);
        foreach (var check in checks)
        {
            var (label, color) = check.Level switch
            {
                HealthLevel.Problem => ("PROBLEM", ConsoleColor.Red),
                HealthLevel.Warning => ("WARNING", ConsoleColor.Yellow),
                _ => ("ok", ConsoleColor.Green)
            };
            ConsoleBuffer.WriteBufferColored($"{label,-7}", color);
            Console.WriteLine($"  {check.Name.PadRight(width)}  {check.Value}");
            if (check.Advice is not null)
                Console.WriteLine($"{new string(' ', width + 11)}{check.Advice}");
        }
        return problems > 0 ? 1 : 0;
    }

    private static string Count(int number, string noun) => $"{number} {noun}{(number == 1 ? "" : "s")}";
}
