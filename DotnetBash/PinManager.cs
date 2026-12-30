using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace DotnetBash;

/// <summary>What a pin can be set to.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<PinUse>))]
public enum PinUse { Unused, Input, InputPullUp, InputPullDown, OutputLow, OutputHigh }

/// <summary>What a group of pins can be used for together.</summary>
public enum PinBus { I2c, Spi, Serial, OneWire, Pwm }

/// <param name="Pin">The GPIO number, not the position on the header.</param>
/// <param name="Name">What is connected to it, in somebody's own words.</param>
/// <param name="Keep">Whether it is set again after a restart.</param>
public sealed record PinSetting(int Pin, PinUse Use, string Name = "", bool Keep = false);

/// <param name="Number">The GPIO number.</param>
/// <param name="Function">What it does now, such as "input", "output" or "SDA1".</param>
/// <param name="Use">What it is set to, or null if a bus or driver has it.</param>
/// <param name="High">Whether there is a voltage on it, or null if that can't be read.</param>
/// <param name="Locked">Why it can't be changed, or null.</param>
/// <param name="Name">See <see cref="PinSetting"/>.</param>
/// <param name="Kept">What it is set to after a restart, or null.</param>
public sealed record PinStatus(int Number, string Function, PinUse? Use, bool? High, string? Locked, string Name, PinUse? Kept);

/// <param name="On">Whether it is turned on in the settings.</param>
/// <param name="Working">Whether it is on now. Some only change with a restart.</param>
public sealed record PinBusStatus(PinBus Bus, bool On, bool Working);

/// <param name="Celsius">What a 1-Wire thermometer reads, or null for other devices and errors.</param>
public sealed record OneWireDevice(string Id, double? Celsius);

/// <param name="Address">Such as 0x3C.</param>
/// <param name="Driver">Whether a driver uses it already.</param>
/// <param name="Hint">What often has that address, or null.</param>
public sealed record I2cDevice(string Address, bool Driver, string? Hint);

public sealed record PinOverview(string Model, IReadOnlyList<PinStatus> Pins, IReadOnlyList<PinBusStatus> Buses, IReadOnlyList<OneWireDevice> OneWire);

/// <summary>Reads and sets up the pins of a Raspberry Pi. Works on every model that has 40 of them.</summary>
public sealed partial class PinManager(ICommandRunner runner)
{
    /// <summary>What is where on the header: a GPIO number, or the name of a power pin. The first is pin 1.</summary>
    public static readonly IReadOnlyList<string> Header =
    [
        "3.3 V", "5 V", "2", "5 V", "3", "Ground", "4", "14", "Ground", "15", "17", "18", "27", "Ground", "22", "23", "3.3 V", "24", "10", "Ground",
        "9", "25", "11", "8", "Ground", "7", "0", "1", "5", "Ground", "6", "12", "13", "Ground", "19", "16", "26", "20", "Ground", "21"
    ];

    private const int PinCount = 28;
    private const string SettingsPath = "/etc/dotnet-linux-utils/pins.json";
    private const string ServiceName = "pi-pins.service";
    private const string PwmStart = "# PWM pins, written by \"pins\". Changes here are lost the next time it runs.";
    private const string PwmEnd = "# End of the PWM pins.";

    /// <summary>Returns null if this machine has no such pins.</summary>
    public async Task<PinOverview?> GetAsync(CancellationToken cancellationToken = default)
    {
        var pins = await GetPinsAsync(cancellationToken);
        if (pins is null)
            return null;
        string model = File.ReadAllText("/sys/firmware/devicetree/base/model").TrimEnd('\0');
        return new PinOverview(model, pins, await GetBusesAsync(pins, cancellationToken), await ReadOneWireAsync(cancellationToken));
    }

    /// <summary>
    /// Sets a pin at once. Refuses pins that something else uses. Needs to run as root, because only root sees what uses them.
    /// </summary>
    public async Task SetAsync(PinSetting setting, CancellationToken cancellationToken = default)
    {
        string name = setting.Name.Trim();
        if (name.Length > 40 || name.Any(char.IsControl))
            throw new ArgumentException("What is connected can have up to 40 characters.");
        if (!Enum.IsDefined(setting.Use))
            throw new ArgumentException("A pin can't be set to that.");
        var pins = await GetPinsAsync(cancellationToken) ?? throw NoPins();
        var pin = pins.FirstOrDefault(p => p.Number == setting.Pin) ?? throw new ArgumentException($"There is no GPIO {setting.Pin}.");
        // Only the name is new. Also possible for pins that something else uses.
        if (pin.Locked is not null && setting is not { Use: PinUse.Unused, Keep: false })
            throw new InvalidOperationException($"GPIO {pin.Number} can't be changed. {pin.Locked}");

        if (pin.Locked is null)
            await ApplyAsync(setting.Pin, setting.Use, cancellationToken);
        setting = setting with { Name = name, Keep = setting.Keep && setting.Use != PinUse.Unused };
        var settings = ReadSettings().Where(s => s.Pin != setting.Pin).ToList();
        if (setting.Keep || name != "")
            settings.Add(setting);
        RootFile.Write(SettingsPath, JsonSerializer.Serialize(settings.OrderBy(s => s.Pin)), everybodyReads: true);
        (await runner.RunAsync("systemctl", [settings.Any(s => s.Keep) ? "enable" : "disable", ServiceName], cancellationToken: cancellationToken))
            .EnsureSuccess("Keeping the pin after a restart");
    }

    /// <summary>Sets the pins that are kept, when this machine starts. systemd runs it, see Packaging/pi-pins.service.</summary>
    public async Task ApplyKeptAsync(Action<string> log, CancellationToken cancellationToken = default)
    {
        var pins = await GetPinsAsync(cancellationToken) ?? throw NoPins();
        foreach (var setting in ReadSettings().Where(s => s.Keep))
        {
            if (pins.FirstOrDefault(p => p.Number == setting.Pin) is not { Locked: null })
            {
                log($"GPIO {setting.Pin} is left alone, because something else uses it now");
                continue;
            }
            await ApplyAsync(setting.Pin, setting.Use, cancellationToken);
            log($"GPIO {setting.Pin} is set to {setting.Use}");
        }
    }

    /// <summary>Turns a bus on or off. Returns whether that needs a restart.</summary>
    public async Task<bool> SetBusAsync(PinBus bus, bool on, CancellationToken cancellationToken = default)
    {
        if (await GetPinsAsync(cancellationToken) is null)
            throw NoPins();
        switch (bus)
        {
            case PinBus.I2c:
                await ConfigureAsync("do_i2c", on);
                break;
            case PinBus.Spi:
                await ConfigureAsync("do_spi", on);
                break;
            case PinBus.Serial:
                await ConfigureAsync("do_serial_hw", on);
                // Up to the Pi 4, the pins can be a login console, which would answer whatever is connected to them.
                if (on && !IsPi5())
                    await ConfigureAsync("do_serial_cons", false);
                break;
            case PinBus.OneWire:
                await ConfigureAsync("do_onewire", on);
                break;
            case PinBus.Pwm:
                await new BootConfig(runner).EditAsync(content => EditPwm(content, on), "before-pins", cancellationToken);
                break;
            default:
                throw new ArgumentException("There is no such bus.");
        }
        var status = (await GetAsync(cancellationToken))!.Buses.First(b => b.Bus == bus);
        if (status.On != on)
            throw new InvalidOperationException("The setting didn't change. Look for another line about it in config.txt.");
        return status.Working != on;

        // The Pi's own tool knows how each model does it. 0 means on.
        async Task ConfigureAsync(string function, bool turnOn)
        {
            var result = await runner.RunAsync("raspi-config", ["nonint", function, turnOn ? "0" : "1"], cancellationToken: cancellationToken);
            if (result.ExitCode == BashExecutor.NotStartedExitCode)
                throw new InvalidOperationException("This needs raspi-config, which isn't installed. Install it with: sudo apt install raspi-config");
            result.EnsureSuccess("Changing the setting");
        }
    }

    /// <summary>Looks for devices on the I2C pins. Needs to run as root.</summary>
    public async Task<IReadOnlyList<I2cDevice>> ScanI2cAsync(CancellationToken cancellationToken = default)
    {
        if (!File.Exists("/dev/i2c-1"))
            throw new InvalidOperationException("Turn I2C on first.");
        var result = await runner.RunAsync("i2cdetect", ["-y", "1"], TimeSpan.FromSeconds(60), cancellationToken);
        if (result.ExitCode == BashExecutor.NotStartedExitCode)
            throw new InvalidOperationException("This needs i2cdetect, which isn't installed. Install it with: sudo apt install i2c-tools");
        return ParseScan(result.EnsureSuccess("Looking for devices").StandardOutput);
    }

    /// <summary>Parses the table of i2cdetect, where each row starts with an address and has 16 cells.</summary>
    public static IReadOnlyList<I2cDevice> ParseScan(string output)
    {
        var devices = new List<I2cDevice>();
        foreach (Match row in ScanRow().Matches(output))
        {
            int start = Convert.ToInt32(row.Groups[1].Value, 16);
            string cells = row.Groups[2].Value;
            // By position, because the cells of reserved addresses are empty.
            for (int i = 0; i < 16 && i * 3 + 3 <= cells.Length; i++)
            {
                string cell = cells.Substring(i * 3, 3).Trim();
                if (cell is not ("" or "--"))
                    devices.Add(new I2cDevice($"0x{start + i:X2}", cell == "UU", Hint(start + i)));
            }
        }
        return devices;
    }

    /// <summary>Parses the output of "pinctrl get", with a line such as "17: op dh pn | hi // GPIO17 = output" for each pin.</summary>
    /// <param name="users">Who uses a pin, by GPIO number.</param>
    public static IReadOnlyList<PinStatus> Parse(string output, IReadOnlyDictionary<int, string> users, IReadOnlyList<PinSetting> settings) =>
        PinLine().Matches(output).Select(m =>
        {
            int number = int.Parse(m.Groups["number"].Value, CultureInfo.InvariantCulture);
            string mode = m.Groups["mode"].Value, function = m.Groups["function"].Value.Trim();
            string[] details = m.Groups["details"].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            bool? high = m.Groups["level"].Value switch { "hi" => true, "lo" => false, _ => null };
            PinUse? use = mode switch
            {
                "no" => PinUse.Unused,
                "ip" => details.Contains("pu") ? PinUse.InputPullUp : details.Contains("pd") ? PinUse.InputPullDown : PinUse.Input,
                "op" => details.Contains("dh") || !details.Contains("dl") && high == true ? PinUse.OutputHigh : PinUse.OutputLow,
                _ => null
            };
            string? locked = number < 2 ? "It is how add-on boards tell the Pi what they are."
                : users.TryGetValue(number, out string? user) ? $"It is in use by \"{user}\"."
                : use is null ? $"It is part of a bus ({function}). Turn that off to use the pin for something else." : null;
            var setting = settings.FirstOrDefault(s => s.Pin == number);
            return new PinStatus(number, function == "none" ? "unused" : function, use, high, locked, setting?.Name ?? "", setting is { Keep: true } ? setting.Use : null);
        }).Where(p => p.Number < PinCount).ToList();

    /// <summary>
    /// Parses /sys/kernel/debug/gpio, where the pins are numbered from a different start for each chip:
    /// " gpio-586 (GPIO17              |my program          ) out hi".
    /// </summary>
    public static IReadOnlyDictionary<int, string> ParseUsers(string text)
    {
        var users = new Dictionary<int, string>();
        int first = -1;
        foreach (string line in text.Split('\n'))
        {
            if (ChipLine().Match(line) is { Success: true } chip)
                // The chip with the header's pins. Its name depends on the model: pinctrl-rp1, pinctrl-bcm2711 or pinctrl-bcm2835.
                first = line.Contains("pinctrl-rp1") || line.Contains("pinctrl-bcm") ? int.Parse(chip.Groups[1].Value, CultureInfo.InvariantCulture) : -1;
            else if (first >= 0 && UserLine().Match(line) is { Success: true } user && user.Groups[2].Value.Trim() is { Length: > 0 } name)
                users[int.Parse(user.Groups[1].Value, CultureInfo.InvariantCulture) - first] = name;
        }
        return users;
    }

    /// <summary>Puts the line for the PWM pins in config.txt, or takes it out.</summary>
    public static string EditPwm(string content, bool on)
    {
        string rest = PwmBlock().Replace(content, "");
        if (!on)
            return rest;
        if (rest.Length > 0 && !rest.EndsWith('\n'))
            rest += "\n";
        return $"{rest}{PwmStart}\n[all]\ndtoverlay=pwm-2chan\ndtoverlay=\n{PwmEnd}\n";
    }

    private async Task<IReadOnlyList<PinStatus>?> GetPinsAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists("/sys/firmware/devicetree/base/model") || !File.ReadAllText("/sys/firmware/devicetree/base/model").StartsWith("Raspberry Pi"))
            return null;
        var result = await runner.RunAsync("pinctrl", ["get", $"0-{PinCount - 1}"], cancellationToken: cancellationToken);
        if (result.ExitCode == BashExecutor.NotStartedExitCode)
            throw new InvalidOperationException("This needs pinctrl, which isn't installed. Install it with: sudo apt install raspi-utils");
        string users = "";
        try
        {
            users = File.ReadAllText("/sys/kernel/debug/gpio");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Only root can read it. Everybody else sees the pins without who uses them.
        }
        return Parse(result.EnsureSuccess("Reading the pins").StandardOutput, ParseUsers(users), ReadSettings());
    }

    private async Task ApplyAsync(int pin, PinUse use, CancellationToken cancellationToken)
    {
        string[] options = use switch
        {
            PinUse.Input => ["ip", "pn"],
            PinUse.InputPullUp => ["ip", "pu"],
            PinUse.InputPullDown => ["ip", "pd"],
            // The level first, so that the pin doesn't show the other one for a moment.
            PinUse.OutputLow => ["op", "pn", "dl"],
            PinUse.OutputHigh => ["op", "pn", "dh"],
            // As the Pi starts: only the first pins are pulled up.
            _ => [IsPi5() ? "no" : "ip", pin <= 8 ? "pu" : "pd"]
        };
        (await runner.RunAsync("pinctrl", ["set", pin.ToString(CultureInfo.InvariantCulture), .. options], cancellationToken: cancellationToken))
            .EnsureSuccess("Setting the pin");
        // It doesn't say when it fails.
        var now = (await GetPinsAsync(cancellationToken))!.First(p => p.Number == pin);
        if (now.Use != use && !(use == PinUse.Unused && now.Use is PinUse.InputPullUp or PinUse.InputPullDown))
            throw new InvalidOperationException($"GPIO {pin} didn't change. It still is: {now.Function}.");
    }

    private async Task<IReadOnlyList<PinBusStatus>> GetBusesAsync(IReadOnlyList<PinStatus> pins, CancellationToken cancellationToken)
    {
        string config = new BootConfig(runner).Read();
        string Function(int pin) => pins.First(p => p.Number == pin).Function;
        return
        [
            new(PinBus.I2c, await IsOnAsync("get_i2c"), File.Exists("/dev/i2c-1")),
            new(PinBus.Spi, await IsOnAsync("get_spi"), File.Exists("/dev/spidev0.0")),
            new(PinBus.Serial, await IsOnAsync("get_serial_hw"), Function(14).StartsWith("TXD")),
            new(PinBus.OneWire, await IsOnAsync("get_onewire"), Directory.Exists("/sys/bus/w1/devices")),
            new(PinBus.Pwm, PwmBlock().IsMatch(config), Function(18).StartsWith("PWM")),
        ];

        async Task<bool> IsOnAsync(string function) =>
            (await runner.RunAsync("raspi-config", ["nonint", function], cancellationToken: cancellationToken)).StandardOutput.Trim() == "0";
    }

    private static async Task<IReadOnlyList<OneWireDevice>> ReadOneWireAsync(CancellationToken cancellationToken)
    {
        const string folder = "/sys/bus/w1/devices";
        if (!Directory.Exists(folder))
            return [];
        var devices = new List<OneWireDevice>();
        foreach (string device in Directory.EnumerateFileSystemEntries(folder).Where(d => Path.GetFileName(d).Contains('-')).Order().Take(20))
        {
            double? celsius = null;
            try
            {
                if (File.Exists($"{device}/temperature")
                    && int.TryParse(await File.ReadAllTextAsync($"{device}/temperature", cancellationToken), out int milliCelsius))
                    celsius = milliCelsius / 1000.0;
            }
            catch (IOException)
            {
                // It was unplugged, or didn't answer.
            }
            devices.Add(new OneWireDevice(Path.GetFileName(device), celsius));
        }
        return devices;
    }

    private static bool IsPi5() =>
        File.Exists("/sys/firmware/devicetree/base/compatible") && File.ReadAllText("/sys/firmware/devicetree/base/compatible").Contains("bcm2712");

    private static IReadOnlyList<PinSetting> ReadSettings() =>
        File.Exists(SettingsPath) ? JsonSerializer.Deserialize<List<PinSetting>>(File.ReadAllText(SettingsPath)) ?? [] : [];

    private static InvalidOperationException NoPins() => new("This machine has no pins that it can control.");

    // Many devices share addresses, so this is only a hint.
    private static string? Hint(int address) => address switch
    {
        0x23 or 0x5C => "light sensor (BH1750)",
        0x20 or 0x21 or 0x22 or 0x24 or 0x25 or 0x26 => "more pins (MCP23017, PCF8574)",
        0x27 or 0x3F => "text display",
        0x29 => "distance or light sensor (VL53L0X, TSL2591)",
        0x36 => "battery gauge (MAX17048)",
        0x38 => "temperature and humidity (AHT20)",
        0x3C or 0x3D => "small OLED display (SSD1306)",
        0x40 or 0x41 => "power meter or servo driver (INA219, PCA9685)",
        0x44 or 0x45 => "temperature and humidity (SHT31)",
        0x48 or 0x49 or 0x4A or 0x4B => "analog inputs (ADS1115)",
        >= 0x50 and <= 0x57 => "memory (EEPROM)",
        0x68 or 0x69 => "clock or motion sensor (DS3231, MPU6050)",
        0x76 or 0x77 => "temperature and pressure (BME280)",
        _ => null
    };

    [GeneratedRegex(@"^ *(?<number>\d+): +(?<mode>\w+)(?<details>[^|\n]*)\| *(?<level>\S+) *// *[^=\n]+= *(?<function>[^\r\n]+)", RegexOptions.Multiline)]
    private static partial Regex PinLine();

    [GeneratedRegex(@"^gpiochip\d+: GPIOs (\d+)-\d+")]
    private static partial Regex ChipLine();

    [GeneratedRegex(@"^ gpio-(\d+) +\([^|]*\|([^)]*)\)")]
    private static partial Regex UserLine();

    [GeneratedRegex(@"^([0-7]0):((?: (?:[0-9a-f]{2}|UU|--|  ))+)", RegexOptions.Multiline)]
    private static partial Regex ScanRow();

    [GeneratedRegex(@"^# PWM pins, written by ""pins""\..*?^# End of the PWM pins\.\r?\n?", RegexOptions.Multiline | RegexOptions.Singleline)]
    private static partial Regex PwmBlock();
}
