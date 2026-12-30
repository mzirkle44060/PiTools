using System.Diagnostics;
using System.Globalization;
using DotnetBash;

public static class BackupModule
{
    public static async Task<int> ProcessModuleCommandAsync(string[] args)
    {
        if (args is [])
        {
            await ShowStatusAsync();
            return 0;
        }
        if (args is not (["run"] or ["days"] or ["days", _] or ["restore", _, _] or ["restore", _, _, _] or ["password"]))
        {
            DisplayBackupHelp();
            return args is ["--help"] ? 0 : 1;
        }
        // The settings and the backups are for root only.
        if (!Environment.IsPrivilegedProcess)
        {
            Console.Error.WriteLine($"This needs administrator rights. Use: sudo backup {string.Join(' ', args)}");
            return 1;
        }

        var backups = new BackupManager(new BashExecutor());
        switch (args)
        {
            case ["run"]:
                await backups.StartAsync();
                ConsoleBuffer.WriteBufferLine("The backup runs in the background, also if you log out.");
                ConsoleBuffer.WriteBufferLine("See how it goes with: backup    or: services log pi-backup");
                return 0;

            case ["password"]:
                string password = await backups.GetPasswordAsync();
                ConsoleBuffer.WriteBufferLine($"Recovery password: {password}");
                ConsoleBuffer.WriteBufferLine("Keep it somewhere other than on this machine. Without it, nobody can open the backups.");
                return 0;

            case ["days"]:
                return await ShowDaysAsync(backups, 1);
            case ["days", var place]:
                return await ShowDaysAsync(backups, ParsePlace(place));

            case ["restore", var place, var day, ..]:
                string target = await backups.StartRestoreAsync((await FindAsync(backups, ParsePlace(place))).Id, day, args.ElementAtOrDefault(3) ?? "");
                ConsoleBuffer.WriteBufferLine($"The files are on their way to {target}. Nothing is overwritten.");
                ConsoleBuffer.WriteBufferLine("See how it goes with: systemctl status pi-restore");
                return 0;

            default:
                throw new UnreachableException();
        }
    }

    private static async Task ShowStatusAsync()
    {
        var report = BackupReport.Read();
        if (report.Results.Count == 0)
        {
            ConsoleBuffer.WriteBufferLine("No backups are set up. Do that on the Backups page of the web app: webdevkit");
            return;
        }
        bool running = await new BackupManager(new BashExecutor()).IsRunningAsync();
        ConsoleBuffer.WriteBufferLine(running ? "A backup is running now." : report.Scheduled ? "There is a backup every day." : "Backups only run when you start them.");
        ConsoleBuffer.WriteBufferLine();
        for (int i = 0; i < report.Results.Count; i++)
        {
            var result = report.Results[i];
            var check = (report with { Results = [result] }).Check(running, DateTimeOffset.Now).FirstOrDefault();
            // Not through the console buffer, which gives some characters a meaning.
            Console.WriteLine($"{i + 1}. {result.Name}");
            Console.WriteLine($"   {check?.Value ?? "No backup yet"}");
        }
    }

    private static async Task<int> ShowDaysAsync(BackupManager backups, int place)
    {
        var destination = await FindAsync(backups, place);
        var snapshots = await backups.GetSnapshotsAsync(destination.Id);
        Console.WriteLine(destination.Name);
        foreach (var snapshot in snapshots)
            Console.WriteLine($"  {snapshot.Id}  {snapshot.Time.ToLocalTime().ToString("ddd yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)}  {snapshot.Machine}");
        if (snapshots.Count == 0)
            Console.WriteLine("  No backup yet");
        return 0;
    }

    private static async Task<BackupDestination> FindAsync(BackupManager backups, int place)
    {
        // Numbered in the same order as in the status.
        var overview = await backups.GetOverviewAsync();
        string? id = overview.Report.Results.ElementAtOrDefault(place - 1)?.Id;
        return overview.Destinations.FirstOrDefault(d => d.Id == id) ?? throw new ArgumentException($"There is no place number {place}. See: backup");
    }

    private static int ParsePlace(string text) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int place) ? place
            : throw new ArgumentException($"\"{text}\" isn't the number of a place. See: backup");

    private static void DisplayBackupHelp()
    {
        ConsoleBuffer.WriteBufferLine("Backup Usage:");
        ConsoleBuffer.WriteBufferLine("backup: Show how the last backups went");
        ConsoleBuffer.WriteBufferLine("sudo backup run: Make one now, in the background");
        ConsoleBuffer.WriteBufferLine("sudo backup days [place]: List the backups at a place, by its number in the list above");
        ConsoleBuffer.WriteBufferLine("sudo backup restore <place> <backup> [path]: Get a file, a folder or everything back, such as:");
        ConsoleBuffer.WriteBufferLine("    sudo backup restore 1 a1b2c3d4 /home/pi/notes.txt");
        ConsoleBuffer.WriteBufferLine($"    It goes to a folder in {BackupManager.RestoredFolder}, so nothing is overwritten");
        ConsoleBuffer.WriteBufferLine("sudo backup password: Show the password that opens the backups");
        ConsoleBuffer.WriteBufferLine("-h, --help: Display this help message");
        ConsoleBuffer.WriteBufferLine("Choose what is backed up, when, and to where on the Backups page of the web app.");
    }
}
