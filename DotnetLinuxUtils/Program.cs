using System;
using DotnetBash;
using Microsoft.Extensions.Configuration;

try
{
    return await EvalModuleAsync(args);
}
catch (Exception ex) when (ex is CommandFailedException or IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
{
    Console.Error.WriteLine($"Error: {ex.Message}");
    return 1;
}

static void DisplayHelp()
{
    ConsoleBuffer.WriteBufferLine("Linux Utilities:");
    ConsoleBuffer.WriteBufferLine("  health           Check the whole machine at a glance");
    ConsoleBuffer.WriteBufferLine("  services         Show your services, read their logs or restart them");
    ConsoleBuffer.WriteBufferLine("  disk             Show free space, drive health and the largest folders");
    ConsoleBuffer.WriteBufferLine("  fan              Show the Pi 5's fan, or make it quieter or cooler");
    ConsoleBuffer.WriteBufferLine("  pins             Show the Pi's GPIO pins, or set them up");
    ConsoleBuffer.WriteBufferLine("  network          Show this machine's addresses, or change them");
    ConsoleBuffer.WriteBufferLine("  wifi             Manage Wi-Fi networks");
    ConsoleBuffer.WriteBufferLine("  router           Be a router or a Wi-Fi access point");
    ConsoleBuffer.WriteBufferLine("  backup           Back up this machine, or get files back");
    ConsoleBuffer.WriteBufferLine("  alerts           Show the email alerts, or check for news now");
    ConsoleBuffer.WriteBufferLine("  updates          Find and install updates");
    ConsoleBuffer.WriteBufferLine("  pis              Show how your other Pis are doing");
    ConsoleBuffer.WriteBufferLine("  machine-history  Show the lowest and highest temperature, load and more of the last days");
    ConsoleBuffer.WriteBufferLine("  security         Show failed logins, open ports, the firewall and SSH");
    ConsoleBuffer.WriteBufferLine("  remote           Show how to reach this machine from anywhere");
    ConsoleBuffer.WriteBufferLine("  containers       Show Docker containers, or update an app");
    ConsoleBuffer.WriteBufferLine("  webdevkit        Run the web app on this machine");
    ConsoleBuffer.WriteBufferLine("  radius-users     Manage FreeRADIUS users");
    ConsoleBuffer.WriteBufferLine("  peek-logs        Search the system log");
    ConsoleBuffer.WriteBufferLine("  claude-pi        Let Claude help you look after this machine");
    ConsoleBuffer.WriteBufferLine("  tmux-keys        Show the tmux keys");
    ConsoleBuffer.WriteBufferLine("  login-screen     Open the tmux screen, or turn it on or off at login");
    ConsoleBuffer.WriteBufferLine("  voltage          Show the Pi's voltages and recent voltage warnings");
    ConsoleBuffer.WriteBufferLine("  usbstatus        Show the Pi's USB power and throttling status");
    ConsoleBuffer.WriteBufferLine("  cls              Clear the screen");
    ConsoleBuffer.WriteBufferLine("  help             Show this list");
    ConsoleBuffer.WriteBufferLine();
    ConsoleBuffer.WriteBufferLine("For health, services, disk, fan, pins, network, wifi, router, backup, alerts, updates, pis, machine-history, security, remote, containers, webdevkit, radius-users, peek-logs, claude-pi and tmux-keys:");
    ConsoleBuffer.WriteBufferLine("  -h, --help     Show how to use the command, such as wifi -h");
    ConsoleBuffer.WriteBufferLine("  -v, --version  Show the installed version");
}

static void ConfigureConsole(IConfiguration config)
{
    if (config == null)
    {
        ConsoleBuffer.WriteBufferLine("Configuration is null. Cannot configure console.");
        return;
    }

    string consoleTitle = config["ConsoleTitle"] ?? "Dotnet Linux Utils";
    Console.Title = consoleTitle;

    string consoleColor = config["ConsoleColor"] ?? "White";
    if (Enum.TryParse(consoleColor, out ConsoleColor color))
    {
        Console.ForegroundColor = color;
    }
    else
    {
        ConsoleBuffer.WriteBuffer($"Invalid console color: {consoleColor}. Defaulting to White.");
        Console.ForegroundColor = ConsoleColor.White;
    }


}

static IConfiguration LoadConfiguration()
{
    var builder = new ConfigurationBuilder()
        .AddEnvironmentVariables()
        .AddJsonFile("configuration.json", optional: false, reloadOnChange: true);

    return builder.Build();
}

static async Task<int> EvalModuleAsync(string[] args)
{
    // Started by systemd, not by people. Standard input and output are the connection to the web app.
    if (args is ["answer-login"] && OperatingSystem.IsLinux())
    {
        await SystemLogin.AnswerAsync(Console.OpenStandardInput(), Console.OpenStandardOutput(), new BashExecutor());
        return 0;
    }

    if (args is ["answer-log"] && OperatingSystem.IsLinux())
    {
        // <4> makes it a warning. Its unit only logs those, because looking at the log shouldn't fill it.
        await LogHelper.AnswerAsync(Console.OpenStandardInput(), Console.OpenStandardOutput(), new BashExecutor(),
            text => Console.Error.WriteLine($"<4>{text}"));
        return 0;
    }

    if (args is ["answer-service"] && OperatingSystem.IsLinux())
    {
        await ServiceHelper.AnswerAsync(Console.OpenStandardInput(), Console.OpenStandardOutput(), new BashExecutor(),
            ServicesModule.ConfiguredNames(LoadConfiguration()), Console.Error.WriteLine);
        return 0;
    }

    if (args is ["answer-network"] && OperatingSystem.IsLinux())
    {
        await NetworkHelper.AnswerAsync(Console.OpenStandardInput(), Console.OpenStandardOutput(), new BashExecutor(),
            LoadConfiguration()["RadiusUsersFilePath"],
            new UtilsConfiguration(Path.Combine(AppContext.BaseDirectory, "configuration.json"), new BashExecutor()), Console.Error.WriteLine);
        return 0;
    }

    if (args is ["answer-claude"] && OperatingSystem.IsLinux())
    {
        await ClaudeHelper.AnswerAsync(
            Console.OpenStandardInput(), Console.OpenStandardOutput(), new BashExecutor(), Console.Error.WriteLine);
        return 0;
    }

    if (args is ["answer-backup"] && OperatingSystem.IsLinux())
    {
        await BackupHelper.AnswerAsync(
            Console.OpenStandardInput(), Console.OpenStandardOutput(), new BashExecutor(), Console.Error.WriteLine);
        return 0;
    }

    // Also started by systemd: the work itself, in the background.
    if (args is ["run-backup"])
        return await new BackupManager(new BashExecutor()).RunAsync(Console.WriteLine) ? 0 : 1;
    if (args is ["run-alerts"])
        return await new AlertManager(new BashExecutor(), ServicesModule.ConfiguredNames(LoadConfiguration()))
            .RunAsync(TimeSpan.FromMinutes(1), Console.WriteLine) ? 0 : 1;
    if (args is ["run-update", ("all" or "security")])
        return await new UpdateManager(new BashExecutor()).InstallAsync(args[1] == "security", Console.WriteLine) ? 0 : 1;
    if (args is ["run-update-check"])
    {
        await new UpdateManager(new BashExecutor()).CheckAsync();
        return 0;
    }
    if (args is ["run-firewall"])
    {
        await new FirewallManager(new BashExecutor()).StartAsync();
        return 0;
    }
    if (args is ["run-blocker"])
    {
        await new LoginBlocker(new BashExecutor()).RunAsync(Console.WriteLine, CancellationToken.None);
        return 0;
    }
    if (args is ["run-remote-setup"])
    {
        await new RemoteManager(new BashExecutor()).SetUpAsync();
        return 0;
    }
    if (args is ["run-containers"])
    {
        await new ContainerManager(new BashExecutor()).RunJobAsync();
        return 0;
    }
    if (args is ["run-pins"])
    {
        await new PinManager(new BashExecutor()).ApplyKeptAsync(Console.WriteLine);
        return 0;
    }
    if (args is ["run-restore"])
    {
        await new BackupManager(new BashExecutor()).RestoreAsync();
        return 0;
    }

    // Also accepted after a module name, so that "wifi -v" works.
    if (args is [("-v" or "--version")] or [_, ("-v" or "--version")])
    {
        Console.WriteLine(VersionInfo.Details);
        return 0;
    }

    // Standard error keeps this line out of piped or saved output.
    // Claude reads all output, so it doesn't get this line with every command. See Packaging/claude-pi.
    if (Environment.GetEnvironmentVariable("DOTNET_LINUX_UTILS_QUIET") != "1")
        Console.Error.WriteLine(VersionInfo.Summary);

    if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
    {
        DisplayHelp();
        return 0;
    }

    var config = LoadConfiguration();
    ConfigureConsole(config);

    // Every module takes any of these as its only argument.
    string[] moduleArgs = args[1..] is ["-h" or "--help" or "help"] ? ["--help"] : args[1..];
    switch (args[0].ToLowerInvariant())
    {
        case "peek-log":
        case "peek-logs":
            return await PeekLog.ProcessModuleCommandAsync(moduleArgs);
        case "wifi":
            return await WifiModule.ProcessModuleCommandAsync(moduleArgs);
        case "radius-users":
            return await RadiusUsers.ProcessModuleCommandAsync(config, moduleArgs);
        case "health":
            return await HealthModule.ProcessModuleCommandAsync(config, moduleArgs);
        case "services":
            return await ServicesModule.ProcessModuleCommandAsync(config, moduleArgs);
        case "disk":
            return await DiskModule.ProcessModuleCommandAsync(moduleArgs);
        case "claude-pi":
            return await ClaudeModule.ProcessModuleCommandAsync(moduleArgs);
        case "network":
            return await NetworkModule.ProcessModuleCommandAsync(moduleArgs);
        case "fan":
            return await FanModule.ProcessModuleCommandAsync(moduleArgs);
        case "pins":
            return await PinModule.ProcessModuleCommandAsync(moduleArgs);
        case "router":
            return await RouterModule.ProcessModuleCommandAsync(moduleArgs);
        case "backup":
            return await BackupModule.ProcessModuleCommandAsync(moduleArgs);
        case "alerts":
            return await AlertModule.ProcessModuleCommandAsync(config, moduleArgs);
        case "updates":
            return await UpdateModule.ProcessModuleCommandAsync(moduleArgs);
        case "pis":
            return await PiModule.ProcessModuleCommandAsync(moduleArgs);
        case "history":
            return HistoryModule.ProcessModuleCommand(moduleArgs);
        case "security":
            return await SecurityModule.ProcessModuleCommandAsync(moduleArgs);
        case "remote":
            return await RemoteModule.ProcessModuleCommandAsync(moduleArgs);
        case "containers":
            return await ContainerModule.ProcessModuleCommandAsync(moduleArgs);
        case "webdevkit":
            return await WebDevKitModule.ProcessModuleCommandAsync(moduleArgs);
        case "tmux-keys":
            return await TmuxKeysModule.ProcessModuleCommandAsync(moduleArgs);
        default:
            ConsoleBuffer.WriteBufferLine($"Unknown module: {args[0]}");
            DisplayHelp();
            return 1;
    }
}
