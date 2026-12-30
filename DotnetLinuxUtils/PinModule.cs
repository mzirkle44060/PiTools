using System.Globalization;
using DotnetBash;

public static class PinModule
{
    public static async Task<int> ProcessModuleCommandAsync(string[] args)
    {
        var pins = new PinManager(new BashExecutor());
        bool change = args is ["set", _, _] or ["set", _, _, "keep"] or [("i2c" or "spi" or "serial" or "1wire" or "pwm"), ("on" or "off")] or ["scan"];
        if (args is not [] && !change)
        {
            DisplayPinHelp();
            return args is ["--help"] ? 0 : 1;
        }
        if (change && !Environment.IsPrivilegedProcess)
        {
            Console.Error.WriteLine($"This needs administrator rights. Use: sudo pins {string.Join(' ', args)}");
            return 1;
        }

        switch (args)
        {
            case ["set", var pin, var use, ..]:
                int number = ParsePin(pin);
                string name = (await pins.GetAsync())?.Pins.FirstOrDefault(p => p.Number == number)?.Name ?? "";
                await pins.SetAsync(new PinSetting(number, ParseUse(use), name, args.Length == 4));
                ConsoleBuffer.WriteBufferLine(args.Length == 4 ? "Set, also after a restart." : "Set, until the next restart.");
                return 0;

            case ["scan"]:
                var devices = await pins.ScanI2cAsync();
                foreach (var device in devices)
                    Console.WriteLine($"  {device.Address}  {(device.Driver ? "in use by a driver" : device.Hint is null ? "" : $"often a {device.Hint}")}");
                if (devices.Count == 0)
                    ConsoleBuffer.WriteBufferLine("No I2C devices were found. Check the wires, and that the device has power.");
                return 0;

            case [var bus, var state]:
                bool restart = await pins.SetBusAsync(ParseBus(bus), state == "on");
                ConsoleBuffer.WriteBufferLine(restart ? "Saved. It applies after a restart: sudo reboot" : "Saved, and it applies now.");
                return 0;

            default:
                return await ShowAsync(pins);
        }
    }

    private static async Task<int> ShowAsync(PinManager manager)
    {
        if (await manager.GetAsync() is not { } overview)
        {
            ConsoleBuffer.WriteBufferLine("This machine has no pins that it can control.");
            return 1;
        }

        Console.WriteLine($"{overview.Model}. The number in the middle is the position on the board.");
        Console.WriteLine();
        for (int i = 0; i < PinManager.Header.Count; i += 2)
            Console.WriteLine($"{Describe(i),34}  {i + 1,2} | {i + 2,-2}  {Describe(i + 1)}".TrimEnd());
        Console.WriteLine();
        Console.WriteLine("On: " + (overview.Buses.Any(b => b.On)
            ? string.Join(", ", overview.Buses.Where(b => b.On).Select(b => $"{Name(b.Bus)}{(b.Working ? "" : " (after a restart)")}")) : "no buses"));
        foreach (var device in overview.OneWire)
            Console.WriteLine($"1-Wire {device.Id}  {(device.Celsius is double c ? FormattableString.Invariant($"{c:0.0} °C") : "")}");
        return 0;

        string Describe(int position)
        {
            string label = PinManager.Header[position];
            if (!int.TryParse(label, out int number) || overview.Pins.FirstOrDefault(p => p.Number == number) is not { } pin)
                return label;
            string level = pin.High switch { true => " high", false => " low", _ => "" };
            string text = $"GPIO {number} {pin.Function}{level}{(pin.Kept is null ? "" : "*")}";
            return pin.Name == "" ? text : $"{pin.Name}: {text}";
        }
    }

    private static string Name(PinBus bus) => bus switch
    {
        PinBus.I2c => "I2C", PinBus.Spi => "SPI", PinBus.Serial => "serial", PinBus.OneWire => "1-Wire", _ => "PWM"
    };

    private static PinBus ParseBus(string text) => text switch
    {
        "i2c" => PinBus.I2c, "spi" => PinBus.Spi, "serial" => PinBus.Serial, "1wire" => PinBus.OneWire, _ => PinBus.Pwm
    };

    private static int ParsePin(string text) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int pin) ? pin
            : throw new ArgumentException($"\"{text}\" isn't a GPIO number, such as 17.");

    private static PinUse ParseUse(string text) => text switch
    {
        "high" => PinUse.OutputHigh, "low" => PinUse.OutputLow, "in" => PinUse.Input,
        "in-up" => PinUse.InputPullUp, "in-down" => PinUse.InputPullDown, "off" => PinUse.Unused,
        _ => throw new ArgumentException("Choose one of: high, low, in, in-up, in-down, off.")
    };

    private static void DisplayPinHelp()
    {
        ConsoleBuffer.WriteBufferLine("Pins Usage, for the GPIO pins of a Raspberry Pi:");
        ConsoleBuffer.WriteBufferLine("pins: Show all 40 pins as they are on the board. A * marks those that are set again after a restart");
        ConsoleBuffer.WriteBufferLine("sudo pins set <GPIO> <use> [keep]: Set a pin now, and with keep also after a restart. Uses:");
        ConsoleBuffer.WriteBufferLine("    high, low      Output 3.3 V or 0 V");
        ConsoleBuffer.WriteBufferLine("    in             Input");
        ConsoleBuffer.WriteBufferLine("    in-up, in-down Input that is high or low while nothing is connected");
        ConsoleBuffer.WriteBufferLine("    off            Not used");
        ConsoleBuffer.WriteBufferLine("sudo pins <i2c|spi|serial|1wire|pwm> <on|off>: Turn a bus on or off");
        ConsoleBuffer.WriteBufferLine("sudo pins scan: Look for I2C devices");
        ConsoleBuffer.WriteBufferLine("-h, --help: Display this help message");
        ConsoleBuffer.WriteBufferLine("GPIO numbers aren't positions on the board. Pins only stand 3.3 V, and give little current: use a driver for");
        ConsoleBuffer.WriteBufferLine("relays and motors.");
    }
}
