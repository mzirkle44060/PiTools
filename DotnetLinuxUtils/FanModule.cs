using System.Globalization;
using DotnetBash;

public static class FanModule
{
    public static async Task<int> ProcessModuleCommandAsync(string[] args)
    {
        var fan = new FanManager(new BashExecutor());
        switch (args)
        {
            case []:
                return ShowStatus(fan);

            case ["quiet"]:
                return await SetAsync(fan, FanManager.Quiet);
            case ["default"]:
                return await SetAsync(fan, FanManager.Default);
            case ["cool"]:
                return await SetAsync(fan, FanManager.Cool);
            case ["set", _, ..]:
                return await SetAsync(fan, args[1..].Select(ParseStep).ToList());

            case ["test"]:
                ConsoleBuffer.WriteBufferLine("Running the fan at full speed for 5 seconds...");
                int rpm = await fan.TestAsync();
                ConsoleBuffer.WriteBufferLine(rpm > 0
                    ? $"The fan works. It reached {rpm} rpm."
                    : "The fan didn't turn. Check its cable, and that nothing blocks it.");
                return rpm > 0 ? 0 : 1;

            default:
                DisplayFanHelp();
                return args is ["--help"] ? 0 : 1;
        }
    }

    private static int ShowStatus(FanManager fan)
    {
        if (fan.GetStatus() is not { } status)
        {
            ConsoleBuffer.WriteBufferLine("This machine has no fan that it can control.");
            ConsoleBuffer.WriteBufferLine("On a Pi 5, the fan has to be plugged in before the Pi starts.");
            return 1;
        }

        ConsoleBuffer.WriteBufferLine($"Temperature:  {Format(status.Celsius)}");
        ConsoleBuffer.WriteBufferLine($"Fan:          {(status.Rpm > 0 ? $"{status.Rpm} rpm" : status.Level > 0 ? "not turning, although it should be" : "off")}");
        ConsoleBuffer.WriteBufferLine();
        ShowSteps(status.Steps, status.Level);
        ConsoleBuffer.WriteBufferLine("It slows down again 5 °C below each step.");
        if (status.StepsAfterRestart is { } next)
        {
            ConsoleBuffer.WriteBufferLine();
            ConsoleBuffer.WriteBufferLine("After a restart:");
            ShowSteps(next, 0);
        }
        return 0;
    }

    private static void ShowSteps(IReadOnlyList<FanStep> steps, int level)
    {
        ConsoleBuffer.WriteBufferLine("  FROM     SPEED");
        for (int i = 0; i < steps.Count; i++)
            ConsoleBuffer.WriteBufferLine($"  {Format(steps[i].Celsius),-7}  {steps[i].Percent,4}%{(i + 1 == level ? "  now" : "")}");
    }

    private static async Task<int> SetAsync(FanManager fan, IReadOnlyList<FanStep> steps)
    {
        bool restart = await fan.SetAsync(steps);
        ConsoleBuffer.WriteBufferLine(restart
            ? "Saved. The temperatures apply now, and the speeds after a restart: sudo reboot"
            : "Saved, and it applies now.");
        ConsoleBuffer.WriteBufferLine();
        return ShowStatus(fan);
    }

    /// <summary>Reads a step such as "50:30", for 30% from 50 degrees.</summary>
    private static FanStep ParseStep(string text) =>
        text.Split(':') is [var celsius, var percent]
            && double.TryParse(celsius, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double c)
            && int.TryParse(percent.TrimEnd('%'), NumberStyles.None, CultureInfo.InvariantCulture, out int p)
            ? new FanStep(c, p)
            : throw new ArgumentException($"\"{text}\" isn't a temperature and a speed, such as 50:30.");

    private static string Format(double celsius) => FormattableString.Invariant($"{celsius:0.#} °C");

    private static void DisplayFanHelp()
    {
        ConsoleBuffer.WriteBufferLine("Fan Usage, for the Raspberry Pi 5:");
        ConsoleBuffer.WriteBufferLine("fan: Show the temperature, the fan's speed and when it speeds up");
        ConsoleBuffer.WriteBufferLine("fan quiet: Start later and turn slower. The Pi runs warmer");
        ConsoleBuffer.WriteBufferLine("fan default: Use the Pi's own settings");
        ConsoleBuffer.WriteBufferLine("fan cool: Start earlier and turn faster");
        ConsoleBuffer.WriteBufferLine("fan set <temperature:speed> x4: Choose all four steps, such as:");
        ConsoleBuffer.WriteBufferLine("    fan set 45:30 55:50 65:75 72:100");
        ConsoleBuffer.WriteBufferLine("fan test: Run the fan at full speed for 5 seconds");
        ConsoleBuffer.WriteBufferLine("-h, --help: Display this help message");
        ConsoleBuffer.WriteBufferLine("Temperatures apply at once. Speeds apply after a restart.");
    }
}
