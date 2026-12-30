using System.Text.RegularExpressions;

namespace DotnetBash;

/// <param name="Kept">Whether the log survives a restart.</param>
/// <param name="CanChange">Whether that is up to this app, and not to the settings of the system.</param>
public sealed record LogKeeping(bool Kept, bool CanChange);

/// <summary>
/// Chooses whether the system log survives a restart. Raspberry Pi OS keeps it in memory to spare the SD card, so what
/// happened before a crash is lost.
/// </summary>
public sealed partial class LogStorage(ICommandRunner runner)
{
    public const int MaxMegabytes = 200;

    private const string SettingsPath = "/etc/systemd/journald.conf.d/zz-dotnet-linux-utils.conf";
    private const string Folder = "/var/log/journal";

    public static LogKeeping Read()
    {
        // The last file decides, by name. A file in /etc replaces one of the same name elsewhere.
        var files = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (string folder in (ReadOnlySpan<string>)["/usr/lib/systemd/journald.conf.d", "/run/systemd/journald.conf.d", "/etc/systemd/journald.conf.d"])
            if (Directory.Exists(folder))
                foreach (string file in Directory.GetFiles(folder, "*.conf"))
                    files[Path.GetFileName(file)] = file;
        string storage = files.Values.Prepend("/etc/systemd/journald.conf").Where(File.Exists)
            .SelectMany(f => Storage().Matches(File.ReadAllText(f))).LastOrDefault()?.Groups[1].Value.ToLowerInvariant() ?? "auto";
        bool kept = storage == "persistent" || storage == "auto" && Directory.Exists(Folder);
        return new LogKeeping(kept, !kept || File.Exists(SettingsPath));
    }

    /// <summary>Needs to run as root.</summary>
    public async Task KeepAsync(bool keep, CancellationToken cancellationToken = default)
    {
        if (keep)
            RootFile.Write(SettingsPath, $"""
                # Written by the Logs page of the web app, which can also take it away.
                [Journal]
                Storage=persistent
                SystemMaxUse={MaxMegabytes}M

                """.Replace("\r\n", "\n"), everybodyReads: true);
        else
            File.Delete(SettingsPath);
        (await runner.RunAsync("systemctl", ["restart", "systemd-journald.service"], cancellationToken: cancellationToken)).EnsureSuccess("Restarting the system log");
        // Moves what is in memory to the drive.
        if (keep)
            (await runner.RunAsync("journalctl", ["--flush"], cancellationToken: cancellationToken)).EnsureSuccess("Saving the system log");
    }

    [GeneratedRegex(@"^\s*Storage\s*=\s*(\w+)", RegexOptions.Multiline)]
    private static partial Regex Storage();
}
