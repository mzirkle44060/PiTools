using System.Text.RegularExpressions;

namespace DotnetBash;

/// <summary>Installs programs from their makers' own package sources, so that they are updated with everything else.</summary>
/// <param name="logPath">Where to write what happens, for a page that shows it.</param>
internal sealed partial class PackageSource(ICommandRunner runner, string logPath)
{
    /// <summary>Returns which system this is, such as "debian" and "trixie".</summary>
    public static async Task<(string Id, string Codename)> GetSystemAsync(CancellationToken cancellationToken)
    {
        string release = await File.ReadAllTextAsync("/etc/os-release", cancellationToken);
        string id = OsId().Match(release).Groups[1].Value, codename = OsCodename().Match(release).Groups[1].Value;
        return id is "debian" or "raspbian" or "ubuntu" && codename != "" ? (id, codename)
            : throw new InvalidOperationException("This only works on Raspberry Pi OS, Debian and Ubuntu.");
    }

    /// <param name="name">Names the files of the source.</param>
    /// <param name="keyUrl">Where the key is that signs the packages.</param>
    /// <param name="address">Where the packages are, and which of them, such as "https://example.com/debian trixie main".</param>
    public async Task InstallAsync(string name, string keyUrl, string address, string[] packages, CancellationToken cancellationToken)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        byte[] key = await http.GetByteArrayAsync(keyUrl, cancellationToken);
        // apt tells the two kinds of keys apart by the end of the name.
        string keyPath = $"/usr/share/keyrings/{name}-archive-keyring.{(key.AsSpan().StartsWith("-----BEGIN"u8) ? "asc" : "gpg")}";
        string listPath = $"/etc/apt/sources.list.d/{name}.list";
        await File.WriteAllBytesAsync(keyPath, key, cancellationToken);
        await File.WriteAllTextAsync(listPath, $"deb [signed-by={keyPath}] {address}\n", cancellationToken);
        if (!OperatingSystem.IsWindows())
        {
            const UnixFileMode everybodyReads = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead;
            File.SetUnixFileMode(keyPath, everybodyReads);
            File.SetUnixFileMode(listPath, everybodyReads);
        }
        // Only the new source, because another one that is broken shouldn't matter here.
        await RunAsync(["apt-get", "update", "-o", $"Dir::Etc::sourcelist=sources.list.d/{name}.list", "-o", "Dir::Etc::sourceparts=-",
            "-o", "APT::Get::List-Cleanup=0", "-o", "APT::Update::Error-Mode=any"], cancellationToken);
        await RunAsync(["apt-get", "install", "-y", "--no-remove", "--no-install-recommends", "-o", "Dpkg::Use-Pty=0", "-o", "DPkg::Lock::Timeout=120", .. packages], cancellationToken);
    }

    /// <summary>Runs a command that writes to the log.</summary>
    public async Task RunAsync(string[] command, CancellationToken cancellationToken)
    {
        var result = await runner.RunAsync("bash", ["-c", "\"${@:2}\" >>\"$1\" 2>&1", "bash", logPath, "env", "DEBIAN_FRONTEND=noninteractive", .. command],
            TimeSpan.FromHours(1), cancellationToken);
        if (!result.Success)
            throw new InvalidOperationException($"{command[0]} {command[1]} {(result.TimedOut ? "took too long" : "didn't work")}.");
    }

    [GeneratedRegex(@"^ID=""?([a-z]+)", RegexOptions.Multiline)]
    private static partial Regex OsId();

    [GeneratedRegex(@"^VERSION_CODENAME=""?([a-z]+)", RegexOptions.Multiline)]
    private static partial Regex OsCodename();
}
