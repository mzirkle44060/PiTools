using System.Globalization;
using System.Text.RegularExpressions;

namespace DotnetBash;

public enum HealthLevel { Ok, Warning, Problem }

/// <param name="Advice">What to do about it, if it isn't OK.</param>
/// <param name="Percent">How full or busy it is, for a meter, or null if that doesn't apply.</param>
public sealed record HealthCheck(
    HealthLevel Level, string Name, string Value, string? Advice = null, double? Percent = null);

/// <summary>Checks a machine's overall health. Checks that it has no sensor for are left out.</summary>
public sealed partial class HealthReader(ICommandRunner runner)
{
    /// <summary>The name of the check for failed services that this machine isn't set up to watch.</summary>
    internal const string OtherServices = "Other services";

    /// <returns>All checks, the most serious first.</returns>
    public async Task<IReadOnlyList<HealthCheck>> CheckAsync(
        IReadOnlyList<string> serviceNames, CancellationToken cancellationToken = default)
    {
        var services = new ServiceManager(runner);
        var disks = new DiskManager(runner);
        var processes = await ProcessSampler.SampleAsync(cancellationToken);
        var checks = new List<HealthCheck?>
        {
            CheckTemperature(ReadFile("/sys/class/thermal/thermal_zone0/temp")),
            await new FanManager(runner).CheckAsync(cancellationToken),
            CheckThrottling(await ReadFirmwareAsync("get_throttled")),
            CheckVoltage(await ReadFirmwareAsync("pmic_read_adc", "EXT5V_V")),
            CheckMemory(ReadFile("/proc/meminfo")),
            CheckLoad(ReadFile("/proc/loadavg"), Environment.ProcessorCount, ProcessSampler.Busiest(processes)),
            BootRecord.Check(BootRecord.Read(), DateTimeOffset.UtcNow),
            CheckZombies(processes),
        };

        checks.AddRange((await disks.GetSpaceAsync(cancellationToken)).Select(CheckSpace));
        checks.AddRange((await disks.GetDrivesAsync(mayAskPassword: false, cancellationToken)).Select(CheckDrive));

        checks.Add(await new RouterManager(runner).CheckAsync(cancellationToken));

        var backups = BackupReport.Read();
        checks.AddRange(backups.Check(
            backups.Results.Any(r => r.Unfinished) && await new BackupManager(runner).IsRunningAsync(cancellationToken), DateTimeOffset.Now));

        checks.AddRange(UpdateReport.Read().Check(UpdateManager.FindRestartReason()));
        checks.Add(await new RemoteManager(runner).CheckAsync(cancellationToken));
        if (Environment.IsPrivilegedProcess)
            checks.AddRange(await new ContainerManager(runner).CheckAsync(cancellationToken));
        checks.Add(AlertReport.Read().Check(DateTimeOffset.Now));

        var statuses = await services.GetStatusAsync(serviceNames, cancellationToken);
        checks.AddRange(statuses.Where(s => s.Installed).Select(CheckService));

        var failed = (await services.GetFailedUnitsAsync(cancellationToken))
            .Except(serviceNames.Select(name => name + ".service"))
            // Told in more detail above.
            .Except([$"{BackupManager.ServiceName}.service", "pi-alerts.service", "pi-update.service", "pi-containers.service"]).ToList();
        if (failed.Count > 0)
            checks.Add(new HealthCheck(HealthLevel.Warning, OtherServices, $"Failed: {string.Join(", ", failed)}",
                "See why with: services log <name>"));

        // OrderBy keeps the order above within each level.
        return checks.OfType<HealthCheck>().OrderByDescending(c => c.Level).ToList();

        async Task<string> ReadFirmwareAsync(params string[] arguments)
        {
            var result = await runner.RunAsync("vcgencmd", arguments, cancellationToken: cancellationToken);
            return result.Success ? result.StandardOutput : "";
        }
    }

    public static HealthCheck? CheckTemperature(string text)
    {
        if (!int.TryParse(text, out int milliCelsius))
            return null;

        // A Pi starts slowing down at 80 degrees.
        double celsius = milliCelsius / 1000.0;
        return Grade("Temperature", Text($"{celsius:F0} °C"), celsius, 70, 80, "Check the fan and airflow.");
    }

    public static HealthCheck? CheckThrottling(string text)
    {
        var match = ThrottledValue().Match(text);
        if (!match.Success)
            return null;

        // Bits 0 to 3 are happening now. Bits 16 to 19 are the same things at any time since startup.
        int flags = Convert.ToInt32(match.Groups[1].Value, 16);
        string Describe(int bits) => string.Join(", ", new[]
        {
            (bits & 1) != 0 ? "low voltage" : null,
            (bits & 2) != 0 ? "speed capped" : null,
            (bits & 4) != 0 ? "slowed down" : null,
            (bits & 8) != 0 ? "temperature limit" : null,
        }.Where(s => s is not null));
        string AdviceFor(int bits) => (bits & 1) != 0
            ? "Use the official power supply and a short, good cable."
            : "Check the fan and airflow.";

        int now = flags & 0xF, earlier = flags >> 16 & 0xF;
        if (now != 0)
            return new HealthCheck(HealthLevel.Problem, "Power", $"Now: {Describe(now)}", AdviceFor(now));
        if (earlier != 0)
            return new HealthCheck(HealthLevel.Warning, "Power", $"Since startup: {Describe(earlier)}", AdviceFor(earlier));
        return new HealthCheck(HealthLevel.Ok, "Power", "No low voltage or slowdowns since startup");
    }

    public static HealthCheck? CheckVoltage(string text)
    {
        if (ParseVoltage(text) is not double volts)
            return null;

        // The Pi reports low voltage at 4.63 V.
        return Grade("Input voltage", Text($"{volts:F2} V"), -volts, -4.8, -4.65,
            "Use the official power supply and a short, good cable.");
    }

    /// <summary>Parses the answer of "vcgencmd pmic_read_adc EXT5V_V", which only a Pi 5 gives.</summary>
    internal static double? ParseVoltage(string text) =>
        VoltageValue().Match(text) is { Success: true } match ? double.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) : null;

    /// <summary>Parses /proc/meminfo.</summary>
    internal static (long Available, long Total)? ParseMemory(string text)
    {
        long? Read(string name) =>
            Regex.Match(text, $@"^{name}: +(\d+) kB", RegexOptions.Multiline) is { Success: true } m
                ? long.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) * 1024
                : null;
        return Read("MemTotal") is long total && Read("MemAvailable") is long available ? (available, total) : null;
    }

    public static HealthCheck? CheckMemory(string text)
    {
        if (ParseMemory(text) is not var (available, total))
            return null;

        double used = 100.0 * (total - available) / total;
        return Grade("Memory", Text($"{used:F0}% used, {FormatSize(available)} free of {FormatSize(total)}"), used, 85, 95,
            "See what is using it with: htop") with { Percent = used };
    }

    /// <summary>Returns null unless many processes ended without their parent clearing them away. A few are harmless.</summary>
    public static HealthCheck? CheckZombies(IReadOnlyList<ProcessUse> processes)
    {
        var zombies = processes.Where(p => p.Zombie).ToList();
        if (zombies.Count < 10)
            return null;
        int parentId = zombies.GroupBy(z => z.ParentId).OrderByDescending(g => g.Count()).First().Key;
        string parent = processes.FirstOrDefault(p => p.Id == parentId)?.Name ?? "unknown";
        return new HealthCheck(HealthLevel.Warning, "Zombies", $"{zombies.Count} ended processes that weren't cleared away",
            $"Most were started by {parent} (process {parentId}). Restarting that clears them.");
    }

    /// <param name="busiest">What uses the most processor time now.</param>
    public static HealthCheck? CheckLoad(string text, int processors, (string Name, double CpuPercent)? busiest = null)
    {
        string[] parts = text.Split(' ');
        if (parts.Length < 3 || !double.TryParse(parts[2], CultureInfo.InvariantCulture, out double load))
            return null;

        // The 15 minute average, so that short bursts don't count. Busy is a warning, never a problem.
        double percent = 100 * load / processors;
        string cause = percent >= 50 && busiest is { CpuPercent: >= 5 } b ? Text($". Now mostly {b.Name}, {b.CpuPercent:F0}%") : "";
        return Grade("Processor", Text($"{percent:F0}% average load over 15 minutes") + cause, percent, 150, double.MaxValue,
            "See what is using it with: htop") with { Percent = percent };
    }

    public static HealthCheck CheckSpace(DiskSpace disk) =>
        Grade($"Disk {disk.MountPoint}",
            $"{disk.PercentUsed}% full, {FormatSize(disk.FreeBytes)} free of {FormatSize(disk.TotalBytes)}",
            disk.PercentUsed, 85, 95, $"Find what is filling it with: disk big {disk.MountPoint}") with { Percent = disk.PercentUsed };

    public static HealthCheck? CheckDrive(Drive drive)
    {
        if (drive.Health is not { } health)
            return null;

        string name = $"Drive {drive.Name}";
        string value = DescribeHealth(health);
        if (health.Warning)
            return new HealthCheck(HealthLevel.Problem, name, value, "The drive reports a critical problem. Back it up now.");
        if (health.Errors > 0)
            return new HealthCheck(HealthLevel.Warning, name, value, "The drive has lost data. Make sure your backups work.");
        return Grade(name, value, health.PercentWorn ?? 0, 80, 100, "Plan to replace the drive.");
    }

    public static HealthCheck CheckService(ServiceStatus service)
    {
        string restarts = service.Restarts == 0 ? "" : $", after {service.Restarts} automatic restarts";
        if (service.Starting)
            return new HealthCheck(HealthLevel.Warning, service.Name, $"Starting{restarts}", service.Restarts == 0
                ? "Check again in a minute."
                : $"See why with: services log {service.Name}");
        if (!service.Running)
            return new HealthCheck(HealthLevel.Problem, service.Name, service.State == "inactive" ? "Stopped" : Capitalize(service.State),
                $"See why with: services log {service.Name}");

        string value = $"Running for {FormatDuration(service.Uptime ?? TimeSpan.Zero)}";
        return service.Restarts == 0
            ? new HealthCheck(HealthLevel.Ok, service.Name, value)
            : new HealthCheck(HealthLevel.Warning, service.Name, value + restarts,
                $"See why with: services log {service.Name}");
    }

    public static string DescribeHealth(DriveHealth health) => string.Join(", ", new[]
    {
        health.TemperatureC is int celsius ? $"{celsius} °C" : null,
        health.PercentWorn is int worn ? $"{worn}% worn" : null,
        health.Errors is long errors ? $"{errors} data errors" : null,
        health.HoursOn is long hours ? $"on for {FormatDuration(TimeSpan.FromHours(hours))} in total" : null,
    }.Where(s => s is not null));

    /// <summary>Formats a size as df -H and drive makers do, with 1 GB as a billion bytes.</summary>
    public static string FormatSize(long bytes)
    {
        string[] units = ["B", "kB", "MB", "GB", "TB"];
        double size = bytes;
        int unit = 0;
        while (size >= 1000 && unit < units.Length - 1)
        {
            size /= 1000;
            unit++;
        }
        return Text($"{size:0.#} {units[unit]}");
    }

    public static string FormatDuration(TimeSpan time) =>
        time.TotalDays >= 1 ? $"{(int)time.TotalDays}d {time.Hours}h"
        : time.TotalHours >= 1 ? $"{time.Hours}h {time.Minutes}m"
        : time.TotalMinutes >= 1 ? $"{time.Minutes}m"
        : $"{time.Seconds}s";

    public static string Capitalize(string text) => text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];

    private static HealthCheck Grade(
        string name, string value, double amount, double warning, double problem, string advice) =>
        amount >= problem ? new HealthCheck(HealthLevel.Problem, name, value, advice)
        : amount >= warning ? new HealthCheck(HealthLevel.Warning, name, value, advice)
        : new HealthCheck(HealthLevel.Ok, name, value);

    private static string Text(FormattableString text) => FormattableString.Invariant(text);

    private static string ReadFile(string path) => File.Exists(path) ? File.ReadAllText(path) : "";

    [GeneratedRegex(@"throttled=0x([0-9a-fA-F]+)")]
    private static partial Regex ThrottledValue();

    [GeneratedRegex(@"EXT5V_V volt\(\d+\)=([\d.]+)V")]
    private static partial Regex VoltageValue();
}
