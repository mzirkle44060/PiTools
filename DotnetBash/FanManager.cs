using System.Buffers.Binary;
using System.Globalization;
using System.Text.RegularExpressions;

namespace DotnetBash;

/// <param name="Celsius">The temperature at which the fan goes to this speed.</param>
public sealed record FanStep(double Celsius, int Percent);

/// <param name="Rpm">How fast it turns now.</param>
/// <param name="Level">Which step it is at, or 0 while it is off.</param>
/// <param name="Steps">What it does now.</param>
/// <param name="StepsAfterRestart">What it does after a restart, if that differs.</param>
public sealed record FanStatus(
    double Celsius, int Rpm, int Level, IReadOnlyList<FanStep> Steps, IReadOnlyList<FanStep>? StepsAfterRestart);

/// <summary>
/// Reads and sets up the fan of a Raspberry Pi 5. The Pi controls the fan itself, in four steps by temperature, so it
/// keeps working if everything else fails.
/// </summary>
/// <param name="root">Where the system's files are. Only for tests.</param>
public sealed partial class FanManager(ICommandRunner runner, string root = "")
{
    /// <summary>The Pi's own settings.</summary>
    public static readonly IReadOnlyList<FanStep> Default = [new(50, 29), new(60, 49), new(67.5, 69), new(75, 98)];

    /// <summary>Starts later and turns slower, so the Pi runs warmer.</summary>
    public static readonly IReadOnlyList<FanStep> Quiet = [new(60, 29), new(67, 40), new(73, 65), new(78, 100)];

    /// <summary>Starts earlier and turns faster, so it can be heard more.</summary>
    public static readonly IReadOnlyList<FanStep> Cool = [new(40, 35), new(50, 55), new(58, 80), new(65, 100)];

    // How far it has to cool down below a step to leave it. This can't be changed without a restart, so it stays the same.
    private const int Hysteresis = 5000;

    private const string BlockStart = "# Fan settings, written by \"fan\". Changes here are lost the next time it runs.";
    private const string BlockEnd = "# End of the fan settings.";

    private readonly BootConfig _config = new(runner, root);

    /// <summary>Returns null if there is no fan that the Pi controls.</summary>
    public FanStatus? GetStatus()
    {
        if (FindFan() is not string fan || FindSensor() is not string sensor || ReadSpeeds() is not { } speeds)
            return null;

        var steps = TripPoints(sensor).Zip(speeds, (trip, speed) => new FanStep(ReadNumber($"{trip}_temp") / 1000.0, speed)).ToList();
        if (steps.Count != Default.Count)
            return null;
        var saved = ReadSaved(_config.Read()) ?? Default;
        return new FanStatus(ReadNumber($"{sensor}/temp") / 1000.0, ReadNumber($"{fan}/fan1_input"),
            ReadLevel(), steps, saved.SequenceEqual(steps) ? null : saved);
    }

    /// <summary>
    /// Saves the steps. The temperatures apply at once, the speeds after a restart. Returns whether a restart is needed.
    /// </summary>
    public async Task<bool> SetAsync(IReadOnlyList<FanStep> steps, CancellationToken cancellationToken = default)
    {
        CheckSteps(steps);
        if (GetStatus() is null)
            throw NoFan();

        await _config.EditAsync(content => Edit(content, steps), "before-fan", cancellationToken);

        foreach (var (trip, step) in TripPoints(FindSensor()!).Zip(steps))
            await RunAsync("Applying the temperatures", ["tee", "--", $"{trip}_temp"],
                MilliCelsius(step).ToString(CultureInfo.InvariantCulture), cancellationToken);
        return GetStatus()?.StepsAfterRestart is not null;
    }

    /// <summary>Runs the fan at full speed for a few seconds and returns how fast it turned.</summary>
    public async Task<int> TestAsync(CancellationToken cancellationToken = default)
    {
        string fan = FindFan() ?? throw NoFan();
        // Puts the speed back even if it is interrupted.
        const string script = """
            old=$(cat "$1/pwm1")
            trap 'echo "$old" >"$1/pwm1"' EXIT
            echo 255 >"$1/pwm1"
            sleep 5
            cat "$1/fan1_input"
            """;
        var result = await RunAsync("Testing the fan",
            ["bash", "-c", script.ReplaceLineEndings("\n"), "bash", fan], null, cancellationToken);
        return int.TryParse(result.StandardOutput, out int rpm) ? rpm : 0;
    }

    /// <summary>For <see cref="HealthReader"/>. Returns null if there is no fan.</summary>
    public async Task<HealthCheck?> CheckAsync(CancellationToken cancellationToken = default)
    {
        var status = GetStatus();
        if (status is { Level: > 0, Rpm: 0 })
        {
            // It may only just have been told to start.
            await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken);
            status = GetStatus();
        }
        return status switch
        {
            null => null,
            { Level: > 0, Rpm: 0 } => new HealthCheck(HealthLevel.Problem, "Fan", "Not turning, although it should be",
                "Check its cable, and that nothing blocks it. Then run: fan test"),
            { Rpm: 0 } => new HealthCheck(HealthLevel.Ok, "Fan", FormattableString.Invariant($"Off until {status.Steps[0].Celsius:0.#} °C")),
            _ => new HealthCheck(HealthLevel.Ok, "Fan", $"{status.Rpm} rpm")
        };
    }

    internal static void CheckSteps(IReadOnlyList<FanStep> steps)
    {
        if (steps.Count != Default.Count)
            throw new ArgumentException($"The fan has {Default.Count} steps, so give {Default.Count} temperatures with their speeds.");
        for (int i = 0; i < steps.Count; i++)
        {
            if (steps[i].Celsius is not (>= 30 and <= 80))
                throw new ArgumentException("Each temperature has to be 30 to 80 °C. The Pi slows down above that.");
            if (steps[i].Percent is < 20 or > 100)
                throw new ArgumentException("Each speed has to be 20 to 100%. Below that, the fan may not turn at all.");
            if (i > 0 && (steps[i].Celsius <= steps[i - 1].Celsius || steps[i].Percent < steps[i - 1].Percent))
                throw new ArgumentException("Each step has to be warmer than the one before it, and not slower.");
        }
        if (steps[^1].Percent < 70)
            throw new ArgumentException("The last speed has to be at least 70%, so that the fan can cool a busy Pi.");
    }

    /// <summary>Puts the steps in config.txt, or takes them out if they are the Pi's own.</summary>
    internal static string Edit(string content, IReadOnlyList<FanStep> steps)
    {
        string rest = Block().Replace(content, "");
        if (steps.SequenceEqual(Default))
            return rest;
        string newLine = content.Contains("\r\n") ? "\r\n" : "\n";
        if (rest.Length > 0 && !rest.EndsWith('\n'))
            rest += newLine;
        // An empty "dtoverlay" makes sure that these settings don't go to an overlay further up.
        string[] lines =
        [
            BlockStart, "[all]", "dtoverlay=",
            .. steps.Select((step, i) =>
                $"dtparam=fan_temp{i}={MilliCelsius(step)},fan_temp{i}_hyst={Hysteresis},fan_temp{i}_speed={ToPwm(step.Percent)}"),
            BlockEnd
        ];
        return rest + string.Concat(lines.Select(line => line + newLine));
    }

    /// <summary>Returns the steps that <see cref="Edit"/> put in config.txt, or null if there are none.</summary>
    internal static IReadOnlyList<FanStep>? ReadSaved(string content)
    {
        var steps = SavedStep().Matches(Block().Match(content).Value)
            .Select(m => new FanStep(int.Parse(m.Groups[1].Value) / 1000.0, ToPercent(int.Parse(m.Groups[2].Value)))).ToList();
        return steps.Count == Default.Count ? steps : null;
    }

    private string? FindFan() => Find("/sys/class/hwmon", "hwmon*", "name", "pwmfan");

    private string? FindSensor() => Find("/sys/class/thermal", "thermal_zone*", "type", "cpu-thermal");

    private int ReadLevel() =>
        Find("/sys/class/thermal", "cooling_device*", "type", "pwm-fan") is string device ? ReadNumber($"{device}/cur_state") : 0;

    /// <summary>Finds a device by the file that says what it is, because the numbers can change with every restart.</summary>
    private string? Find(string folder, string pattern, string file, string content) =>
        Directory.Exists(root + folder)
            ? Directory.EnumerateDirectories(root + folder, pattern)
                .FirstOrDefault(d => File.Exists($"{d}/{file}") && File.ReadAllText($"{d}/{file}").Trim() == content)
            : null;

    /// <summary>Returns the start of the file names for each step, from cool to hot.</summary>
    private static IEnumerable<string> TripPoints(string sensor) =>
        Enumerable.Range(0, 16).Select(i => $"{sensor}/trip_point_{i}")
            .Where(trip => File.Exists($"{trip}_type") && File.ReadAllText($"{trip}_type").Trim() == "active");

    /// <summary>Returns the speed of each step, which the Pi reads once when it starts.</summary>
    private IReadOnlyList<int>? ReadSpeeds()
    {
        string path = $"{root}/sys/firmware/devicetree/base/cooling_fan/cooling-levels";
        if (!File.Exists(path))
            return null;
        byte[] bytes = File.ReadAllBytes(path);
        // The first is for when it is off.
        return Enumerable.Range(1, Math.Max(0, bytes.Length / 4 - 1))
            .Select(i => ToPercent((int)BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(i * 4)))).ToList();
    }

    private static int ReadNumber(string path) =>
        int.TryParse(File.ReadAllText(path), NumberStyles.AllowLeadingSign | NumberStyles.AllowTrailingWhite,
            CultureInfo.InvariantCulture, out int value) ? value : 0;

    private static int MilliCelsius(FanStep step) => (int)Math.Round(step.Celsius * 1000);

    private static int ToPwm(int percent) => (int)Math.Round(percent * 255 / 100.0);

    private static int ToPercent(int pwm) => (int)Math.Round(pwm * 100 / 255.0);

    private static InvalidOperationException NoFan() =>
        new("This machine has no fan that it can control. On a Pi 5, the fan has to be plugged in before the Pi starts.");

    private async Task<CommandResult> RunAsync(
        string action, string[] command, string? standardInput, CancellationToken cancellationToken)
    {
        var result = await runner.RunAsync("sudo", command, cancellationToken: cancellationToken, standardInput: standardInput);
        return result.EnsureSuccess(action);
    }

    [GeneratedRegex(@"^# Fan settings, written by ""fan""\..*?^# End of the fan settings\.\r?\n?", RegexOptions.Multiline | RegexOptions.Singleline)]
    private static partial Regex Block();

    [GeneratedRegex(@"fan_temp\d=(\d+),.*?_speed=(\d+)")]
    private static partial Regex SavedStep();
}
