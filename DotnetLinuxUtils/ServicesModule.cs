using DotnetBash;
using Microsoft.Extensions.Configuration;

public static class ServicesModule
{
    public static IReadOnlyList<string> ConfiguredNames(IConfiguration config) =>
        config.GetSection("Services").Get<string[]>() ?? [];

    public static async Task<int> ProcessModuleCommandAsync(IConfiguration config, string[] args)
    {
        var services = new ServiceManager(new BashExecutor());
        var names = ConfiguredNames(config);

        switch (args)
        {
            case []:
                return await ListAsync(services, names);

            case ["log", var typed]:
                var logged = await FindAsync(services, names, typed);
                if (logged is null)
                    return 1;
                ConsoleBuffer.WriteBufferLine($"Last 50 log lines of {logged.Name}:");
                ConsoleBuffer.DisplayPagedString(
                    await services.GetLogAsync(logged.Name, 50), ['\n'], ConsoleBuffer.LinesPerPage);
                return 0;

            case ["restart", var typed, .. var rest] when rest is [] or ["-y"]:
                var service = await FindAsync(services, names, typed);
                if (service is null)
                    return 1;
                if (rest is [] && !Confirm($"Restart {service.Name} ({service.Description})?"))
                {
                    ConsoleBuffer.WriteBufferLine("Nothing was changed.");
                    return 1;
                }
                ConsoleBuffer.WriteBufferLine($"Restarting {service.Name}...");
                await services.RestartAsync(service.Name);
                return await ListAsync(services, [service.Name]);

            default:
                DisplayServicesHelp();
                return args is ["--help"] ? 0 : 1;
        }
    }

    private static async Task<int> ListAsync(ServiceManager services, IReadOnlyList<string> names)
    {
        if (names.Count == 0)
        {
            ConsoleBuffer.WriteBufferLine("No services are listed in configuration.json. Add them under \"Services\".");
            return 1;
        }

        var statuses = await services.GetStatusAsync(names, processes: await ProcessSampler.SampleAsync());
        bool restarted = statuses.Any(s => s.Restarts > 0);
        int width = Math.Max("SERVICE".Length, statuses.Max(s => s.Name.Length));
        ConsoleBuffer.WriteBufferLine($"{"SERVICE".PadRight(width)}  {"STATE",-14}{"UP FOR",-10}{"MEMORY",-10}{"CPU",4}{(restarted ? "  RESTARTS" : "")}");
        foreach (var service in statuses)
        {
            var (state, color) = !service.Installed ? ("not installed", ConsoleColor.DarkGray)
                : service.Running ? ("running", ConsoleColor.Green)
                : service.Starting ? ("starting", ConsoleColor.Yellow)
                : (service.State, ConsoleColor.Red);
            Console.Write($"{service.Name.PadRight(width)}  ");
            ConsoleBuffer.WriteBufferColored($"{state,-14}", color);
            string uptime = service.Uptime is TimeSpan time ? HealthReader.FormatDuration(time) : "-";
            string memory = service.MemoryBytes is long bytes ? HealthReader.FormatSize(bytes) : "-";
            string cpu = service.CpuPercent is double percent ? $"{Math.Round(percent)}%" : "-";
            // Only the ones that systemd did by itself, because the service had stopped working.
            string restarts = restarted && service.Restarts > 0 ? $"  {service.Restarts}" : "";
            Console.WriteLine($"{uptime,-10}{memory,-10}{cpu,4}{restarts}");
        }
        return statuses.Any(s => s.Installed && !s.Running && !s.Starting) ? 1 : 0;
    }

    /// <summary>Finds a service by its name or, if it is listed in the configuration, by any unique part of it.</summary>
    private static async Task<ServiceStatus?> FindAsync(ServiceManager services, IReadOnlyList<string> names, string typed)
    {
        var matches = names.Contains(typed) ? []
            : names.Where(n => n.Contains(typed, StringComparison.OrdinalIgnoreCase)).ToList();
        if (matches.Count > 1)
        {
            ConsoleBuffer.WriteBufferLine($"\"{typed}\" could be {string.Join(" or ", matches)}. Type more of the name.");
            return null;
        }

        var service = (await services.GetStatusAsync([matches.Count == 1 ? matches[0] : typed]))[0];
        if (service.Installed)
            return service;
        ConsoleBuffer.WriteBufferLine($"There is no service called {typed}.");
        return null;
    }

    private static bool Confirm(string question)
    {
        if (Console.IsInputRedirected)
        {
            ConsoleBuffer.WriteBufferLine("Add -y to restart without being asked.");
            return false;
        }
        Console.Write($"{question} [y/N] ");
        return Console.ReadLine()?.Trim().ToLowerInvariant() is "y" or "yes";
    }

    private static void DisplayServicesHelp()
    {
        ConsoleBuffer.WriteBufferLine("Services Usage:");
        ConsoleBuffer.WriteBufferLine("services: Show your services, how long they have run and the memory they use");
        ConsoleBuffer.WriteBufferLine("    CPU is the share of the whole machine. RESTARTS shows if one had to be restarted automatically.");
        ConsoleBuffer.WriteBufferLine("services log <name>: Show the last 50 log lines of a service");
        ConsoleBuffer.WriteBufferLine("services restart <name>: Restart a service, after asking (-y: without asking)");
        ConsoleBuffer.WriteBufferLine("-h, --help: Display this help message");
        ConsoleBuffer.WriteBufferLine("Part of a name is enough, such as rabbit.");
        ConsoleBuffer.WriteBufferLine("The list is in /opt/dotnet-linux-utils/configuration.json");
    }
}
