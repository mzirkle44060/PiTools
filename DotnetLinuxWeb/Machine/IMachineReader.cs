using DotnetBash;

namespace DotnetLinuxWeb.Machine;

/// <param name="Checks">Everything but the services below, the most serious first.</param>
/// <param name="Services">The services that this machine is set up to watch and that are installed.</param>
public sealed record MachineSnapshot(
    TimeSpan Uptime, IReadOnlyList<HealthCheck> Checks, IReadOnlyList<ServiceStatus> Services, DateTimeOffset ReadAt)
{
    public IEnumerable<HealthCheck> Troubles =>
        Checks.Concat(Services.Select(HealthReader.CheckService))
            .Where(c => c.Level != HealthLevel.Ok)
            .OrderByDescending(c => c.Level);
}

public interface IMachineReader
{
    Task<MachineSnapshot> ReadAsync();
}

/// <summary>Reads the machine that the app runs on, in the same way as the "health" and "services" commands.</summary>
public sealed class SystemMachineReader(ICommandRunner runner, IConfiguration configuration) : IMachineReader
{
    public async Task<MachineSnapshot> ReadAsync()
    {
        string[] names = configuration.GetSection("Services").Get<string[]>() ?? [];
        var checks = await new HealthReader(runner).CheckAsync(names);
        var services = await new ServiceManager(runner).GetStatusAsync(names, processes: await ProcessSampler.SampleAsync());
        return new MachineSnapshot(
            TimeSpan.FromMilliseconds(Environment.TickCount64),
            checks.Where(c => !names.Contains(c.Name)).ToList(),
            services.Where(s => s.Installed).ToList(),
            DateTimeOffset.Now);
    }
}

/// <summary>Made-up readings, for developing on Windows. Program.cs never uses it on Linux or outside development.</summary>
public sealed class SampleMachineReader : IMachineReader
{
    public Task<MachineSnapshot> ReadAsync()
    {
        double load = Random.Shared.Next(5, 60);
        return Task.FromResult(new MachineSnapshot(new TimeSpan(3, 4, 12, 0),
        [
            new(HealthLevel.Warning, "Power", "Since startup: low voltage", "Use the official power supply and a short, good cable."),
            new(HealthLevel.Ok, "Temperature", "47 °C"),
            new(HealthLevel.Ok, "Input voltage", "5.03 V"),
            new(HealthLevel.Ok, "Memory", "23% used, 13.1 GB free of 17 GB", Percent: 23),
            new(HealthLevel.Ok, "Processor", $"{load}% average load over 15 minutes", Percent: load),
            new(HealthLevel.Ok, "Disk /", "42% full, 145 GB free of 250.4 GB", Percent: 42),
        ],
        [
            new("mongod", "MongoDB Database Server", true, "active", new TimeSpan(3, 4, 11, 0), 104_000_000, 2, 4.2),
            new("influxdb", "Time series database", true, "failed", null, null, 3),
        ], DateTimeOffset.Now));
    }
}
