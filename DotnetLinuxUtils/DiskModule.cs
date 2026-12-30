using DotnetBash;

public static class DiskModule
{
    public static async Task<int> ProcessModuleCommandAsync(string[] args)
    {
        var disks = new DiskManager(new BashExecutor());
        switch (args)
        {
            case []:
                await ShowOverviewAsync(disks);
                return 0;

            case ["big"] or ["big", _]:
                string path = args.Length == 2 ? Path.GetFullPath(args[1]) : "/";
                if (!Directory.Exists(path))
                {
                    ConsoleBuffer.WriteBufferLine($"There is no folder {path}.");
                    return 1;
                }
                ConsoleBuffer.WriteBufferLine($"Measuring {path}. This can take a few minutes on a large disk...");
                var folders = await disks.GetLargestFoldersAsync(path, 15);
                if (folders.Count == 0)
                    ConsoleBuffer.WriteBufferLine("It has no folders inside.");
                foreach (var folder in folders)
                    ConsoleBuffer.WriteBufferLine($"{HealthReader.FormatSize(folder.Bytes),9}  {folder.Path}");
                if (folders.Count > 0)
                    ConsoleBuffer.WriteBufferLine($"Look inside one with: disk big '{folders[0].Path}'");
                return 0;

            default:
                DisplayDiskHelp();
                return args is ["--help"] ? 0 : 1;
        }
    }

    private static async Task ShowOverviewAsync(DiskManager disks)
    {
        var spaces = await disks.GetSpaceAsync();
        int width = Math.Max("FOLDER".Length, spaces.Max(s => s.MountPoint.Length));
        ConsoleBuffer.WriteBufferLine($"{"FOLDER".PadRight(width)}  {"FULL",4}  {"FREE",9}  {"SIZE",9}  DEVICE");
        foreach (var space in spaces)
        {
            Console.Write($"{space.MountPoint.PadRight(width)}  ");
            ConsoleBuffer.WriteBufferColored($"{space.PercentUsed,3}%", HealthReader.CheckSpace(space).Level switch
            {
                HealthLevel.Problem => ConsoleColor.Red,
                HealthLevel.Warning => ConsoleColor.Yellow,
                _ => ConsoleColor.Green
            });
            Console.WriteLine($"  {HealthReader.FormatSize(space.FreeBytes),9}  "
                + $"{HealthReader.FormatSize(space.TotalBytes),9}  {space.Device}");
        }

        Console.WriteLine();
        foreach (var drive in await disks.GetDrivesAsync(mayAskPassword: true))
        {
            string health = drive.Health is not null ? HealthReader.DescribeHealth(drive.Health)
                : drive.Name.StartsWith("nvme") ? "health unknown; to see it: sudo apt install nvme-cli"
                : "doesn't report its health";
            ConsoleBuffer.WriteBufferLine(
                $"{drive.Name}: {drive.Model} {HealthReader.FormatSize(drive.Bytes)}".Replace("  ", " "));
            ConsoleBuffer.WriteBufferLine($"  {health}");
            if (HealthReader.CheckDrive(drive) is { Advice: string advice } check)
                ConsoleBuffer.WriteBufferColored($"  {advice}{Environment.NewLine}",
                    check.Level == HealthLevel.Problem ? ConsoleColor.Red : ConsoleColor.Yellow);
        }
    }

    private static void DisplayDiskHelp()
    {
        ConsoleBuffer.WriteBufferLine("Disk Usage:");
        ConsoleBuffer.WriteBufferLine("disk: Show the free space and the health of the drives");
        ConsoleBuffer.WriteBufferLine("disk big: Show the largest folders on the system disk");
        ConsoleBuffer.WriteBufferLine("disk big <folder>: Show the largest folders inside a folder");
        ConsoleBuffer.WriteBufferLine("-h, --help: Display this help message");
    }
}
