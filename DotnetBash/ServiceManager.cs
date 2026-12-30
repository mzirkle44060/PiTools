using System.Globalization;

namespace DotnetBash;

/// <param name="Installed">False if the machine has no such service.</param>
/// <param name="State">systemd's state, such as "active", "failed" or "inactive".</param>
/// <param name="Uptime">How long it has been running, or null if it isn't.</param>
/// <param name="CpuPercent">How much of the whole machine's processor time it uses now, or null if that wasn't measured.</param>
/// <param name="MemoryBytes">Memory used by all its processes, or null if unknown.</param>
public sealed record ServiceStatus(
    string Name, string Description, bool Installed, string State, TimeSpan? Uptime, long? MemoryBytes, int Restarts,
    double? CpuPercent = null)
{
    public bool Running => State is "active" or "reloading";

    /// <summary>Starting up, or waiting to be restarted after a crash.</summary>
    public bool Starting => State == "activating";
}

/// <summary>Inspects and restarts systemd services.</summary>
public sealed class ServiceManager(ICommandRunner runner)
{
    private const string Properties =
        "Description,LoadState,ActiveState,ActiveEnterTimestampMonotonic,MemoryCurrent,ControlGroup,NRestarts";

    /// <param name="processes">What the processes are doing, to include how busy each service is.</param>
    public async Task<IReadOnlyList<ServiceStatus>> GetStatusAsync(
        IReadOnlyList<string> names, CancellationToken cancellationToken = default, IReadOnlyList<ProcessUse>? processes = null)
    {
        if (names.Count == 0)
            return [];

        var result = await runner.RunAsync("systemctl",
            ["show", "-p", Properties, "--", .. names.Select(UnitName)], cancellationToken: cancellationToken);
        result.EnsureSuccess("Reading the services");
        var statuses = ParseStatus(names, result.StandardOutput, SystemUptime());
        return processes is null ? statuses : statuses.Select(s => s.Running
            ? s with { CpuPercent = processes.Where(p => p.Name == s.Name).Sum(p => p.CpuPercent) } : s).ToList();
    }

    /// <summary>Returns the services that start with this machine.</summary>
    public async Task<IReadOnlyList<string>> GetEnabledAsync(CancellationToken cancellationToken = default)
    {
        var result = await runner.RunAsync("systemctl",
            ["list-unit-files", "--type=service", "--state=enabled", "--plain", "--no-legend"], cancellationToken: cancellationToken);
        return result.EnsureSuccess("Listing the services").StandardOutput
            .Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => line.Split(' ')[0])
            // Names ending in @ are templates for other services.
            .Where(unit => unit.EndsWith(".service") && !unit.EndsWith("@.service")).Select(unit => unit[..^".service".Length])
            .Order(StringComparer.OrdinalIgnoreCase).ToList();
    }

    public async Task<string> GetLogAsync(string name, int lines, CancellationToken cancellationToken = default)
    {
        var result = await runner.RunAsync("journalctl",
            ["--no-pager", "-n", lines.ToString(CultureInfo.InvariantCulture), $"--unit={UnitName(name)}"],
            cancellationToken: cancellationToken);
        return result.EnsureSuccess($"Reading the log of {name}").StandardOutput;
    }

    public async Task RestartAsync(string name, CancellationToken cancellationToken = default)
    {
        // Some services take minutes to stop and start cleanly.
        var result = await runner.RunAsync("sudo", ["systemctl", "restart", "--", UnitName(name)],
            TimeSpan.FromMinutes(10), cancellationToken);
        result.EnsureSuccess($"Restarting {name}");
    }

    /// <summary>Returns the names of all services and other units that systemd marks as failed.</summary>
    public async Task<IReadOnlyList<string>> GetFailedUnitsAsync(CancellationToken cancellationToken = default)
    {
        var result = await runner.RunAsync("systemctl",
            ["list-units", "--failed", "--plain", "--no-legend"], cancellationToken: cancellationToken);
        return result.EnsureSuccess("Reading the failed services").StandardOutput
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Trim().Split(' ')[0])
            .ToList();
    }

    /// <summary>Parses "systemctl show" output: one block of Name=value lines per service, in the order asked for.</summary>
    public static IReadOnlyList<ServiceStatus> ParseStatus(
        IReadOnlyList<string> names, string output, TimeSpan systemUptime)
    {
        string[] blocks = output.Trim('\n').Split("\n\n");
        return names.Select((name, i) =>
        {
            var values = (i < blocks.Length ? blocks[i] : "").Split('\n')
                .Select(line => line.Split('=', 2))
                .Where(pair => pair.Length == 2)
                .ToDictionary(pair => pair[0], pair => pair[1]);
            string Value(string key) => values.GetValueOrDefault(key, "");

            bool running = Value("ActiveState") is "active" or "reloading";
            TimeSpan? uptime = running && long.TryParse(Value("ActiveEnterTimestampMonotonic"), out long since)
                ? systemUptime - TimeSpan.FromMicroseconds(since)
                : null;
            // Raspberry Pi OS turns off memory accounting, so add up the processes instead.
            long? memory = !running ? null
                : long.TryParse(Value("MemoryCurrent"), out long current) ? current
                : ProcessMemory(Value("ControlGroup"));

            return new ServiceStatus(name, Value("Description"), Value("LoadState") is not ("not-found" or ""),
                Value("ActiveState"), uptime, memory, int.TryParse(Value("NRestarts"), out int restarts) ? restarts : 0);
        }).ToList();
    }

    private static string UnitName(string name) => name.Contains('.') ? name : name + ".service";

    private static TimeSpan SystemUptime()
    {
        string seconds = File.ReadAllText("/proc/uptime").Split(' ')[0];
        return TimeSpan.FromSeconds(double.Parse(seconds, CultureInfo.InvariantCulture));
    }

    private static long? ProcessMemory(string controlGroup)
    {
        string folder = "/sys/fs/cgroup" + controlGroup;
        if (controlGroup.Length < 2 || !Directory.Exists(folder))
            return null;

        long total = 0;
        try
        {
            foreach (string file in Directory.EnumerateFiles(folder, "cgroup.procs", SearchOption.AllDirectories))
                foreach (string process in File.ReadLines(file))
                    total += ResidentMemory(process);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
        return total > 0 ? total : null;
    }

    private static long ResidentMemory(string processId)
    {
        try
        {
            // For example "VmRSS:     123456 kB".
            string? line = File.ReadLines($"/proc/{processId}/status").FirstOrDefault(l => l.StartsWith("VmRSS:"));
            return line is null ? 0 : long.Parse(line.Split(' ', StringSplitOptions.RemoveEmptyEntries)[^2]) * 1024;
        }
        catch (IOException)
        {
            return 0; // It ended in the meantime.
        }
    }
}
