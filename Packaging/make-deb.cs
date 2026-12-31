// Builds a .deb on any system, so packaging on Windows needs no Linux tools.
// package.ps1 runs it: dotnet run make-deb.cs <publish folder> <version> <architecture> <output file>
#:property PublishAot=false

using System.Formats.Tar;
using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Text;

const string AppDir = "opt/dotnet-linux-utils";
const string DocDir = "usr/share/doc/pitools";
const string PamFile = "etc/pam.d/webdevkit";
const string ProfileScript = "etc/profile.d/dotnet-linux-utils.sh";
const UnixFileMode Mode644 = (UnixFileMode)0b110_100_100;
const UnixFileMode Mode755 = (UnixFileMode)0b111_101_101;

if (args is not [var publishDir, var version, var architecture, var outputPath])
{
    Console.Error.WriteLine("Usage: make-deb.cs <publish folder> <version> <architecture> <output file>");
    return 1;
}

byte[] app = File.ReadAllBytes(Path.Combine(publishDir, "DotnetLinuxUtils"));
byte[] configuration = File.ReadAllBytes(Path.Combine(publishDir, "configuration.json"));

// package.ps1 publishes the web app inside the folder of the main one.
string webDir = Path.Combine(publishDir, "web");
long webSize = Directory.EnumerateFiles(webDir, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length);

// The build copies these from the .NET that it bundles: a license and notices for each of its two parts.
string licensesDir = Path.Combine(publishDir, "licenses");
string[] runtimeLicenses = Directory.Exists(licensesDir) ? Directory.GetFiles(licensesDir) : [];
if (runtimeLicenses.Length != 4)
{
    Console.Error.WriteLine($"The licenses of .NET are missing in {licensesDir}.");
    return 1;
}

byte[] data = TarGz(tar =>
{
    AddDirectories(tar, "etc", "etc/pam.d", "etc/profile.d", "opt", AppDir, "usr", "usr/bin",
        "usr/lib", "usr/lib/sysusers.d", "usr/lib/systemd", "usr/lib/systemd/system",
        "usr/share", "usr/share/doc", DocDir, $"{DocDir}/licenses");
    // Debian expects the license in a file with this name.
    AddScript(tar, $"{DocDir}/copyright", "../LICENSE", Mode644);
    AddScript(tar, $"{DocDir}/THIRD-PARTY-NOTICES.md", "../THIRD-PARTY-NOTICES.md", Mode644);
    foreach (string license in runtimeLicenses.Concat(Directory.GetFiles(Path.Combine(ScriptDir(), "licenses"))))
        AddScript(tar, $"{DocDir}/licenses/{Path.GetFileName(license)}", Path.GetFullPath(license), Mode644);
    AddFile(tar, $"{AppDir}/DotnetLinuxUtils", app, Mode755);
    AddFile(tar, $"{AppDir}/configuration.json", configuration, Mode644);
    AddFolder(tar, $"{AppDir}/web", webDir);
    AddDirectories(tar, $"{AppDir}/claude", $"{AppDir}/claude/bin");
    AddScript(tar, $"{AppDir}/claude/bin/sudo", "claude-sudo", Mode755);
    AddScript(tar, $"{AppDir}/claude/ask-password", "claude-ask-password", Mode755);
    AddScript(tar, $"{AppDir}/claude/settings.json", "claude-settings.json", Mode644);
    AddScript(tar, $"{AppDir}/claude/guide.md", "claude-guide.md", Mode644);
    AddScript(tar, $"{AppDir}/claude/guide-web.md", "claude-guide-web.md", Mode644);
    AddCommand(tar, "health", "health");
    AddCommand(tar, "services", "services");
    AddCommand(tar, "disk", "disk");
    AddCommand(tar, "fan", "fan");
    AddCommand(tar, "pins", "pins");
    AddCommand(tar, "network", "network");
    AddCommand(tar, "wifi", "wifi");
    AddCommand(tar, "router", "router");
    AddCommand(tar, "backup", "backup");
    AddCommand(tar, "alerts", "alerts");
    AddCommand(tar, "updates", "updates");
    AddCommand(tar, "pis", "pis");
    AddCommand(tar, "security", "security");
    AddCommand(tar, "remote", "remote");
    AddCommand(tar, "containers", "containers");
    // Not "history", which every shell has itself.
    AddCommand(tar, "machine-history", "history");
    AddCommand(tar, "webdevkit", "webdevkit");
    AddCommand(tar, "radius-users", "radius-users");
    AddCommand(tar, "peek-logs", "peek-log");
    AddCommand(tar, "tmux-keys", "tmux-keys");
    AddScript(tar, "usr/bin/claude-pi", "claude-pi", Mode755);
    AddScript(tar, "usr/bin/help", "help", Mode755);
    AddScript(tar, "usr/bin/login-screen", "login-screen", Mode755);
    AddScript(tar, "usr/bin/cls", "../Bin/cls", Mode755);
    AddScript(tar, "usr/bin/voltage", "../Scripts/voltage.sh", Mode755);
    AddScript(tar, "usr/bin/usbstatus", "../Scripts/rpiusbstatus.sh", Mode755);
    AddScript(tar, ProfileScript, "profile.sh", Mode644);
    AddScript(tar, $"{AppDir}/boot-record", "boot-record", Mode755);
    AddScript(tar, "usr/lib/systemd/system/boot-record.service", "boot-record.service", Mode644);
    AddScript(tar, "usr/lib/systemd/system/router-wifi.service", "router-wifi.service", Mode644);
    AddScript(tar, "usr/lib/systemd/system/webdevkit.service", "webdevkit.service", Mode644);
    AddScript(tar, "usr/lib/systemd/system/webdevkit-login.socket", "webdevkit-login.socket", Mode644);
    AddScript(tar, "usr/lib/systemd/system/webdevkit-login@.service", "webdevkit-login@.service", Mode644);
    AddScript(tar, "usr/lib/systemd/system/webdevkit-claude.socket", "webdevkit-claude.socket", Mode644);
    AddScript(tar, "usr/lib/systemd/system/webdevkit-claude@.service", "webdevkit-claude@.service", Mode644);
    AddScript(tar, "usr/lib/systemd/system/webdevkit-log.socket", "webdevkit-log.socket", Mode644);
    AddScript(tar, "usr/lib/systemd/system/webdevkit-log@.service", "webdevkit-log@.service", Mode644);
    AddScript(tar, "usr/lib/systemd/system/webdevkit-service.socket", "webdevkit-service.socket", Mode644);
    AddScript(tar, "usr/lib/systemd/system/webdevkit-service@.service", "webdevkit-service@.service", Mode644);
    AddScript(tar, "usr/lib/systemd/system/webdevkit-network.socket", "webdevkit-network.socket", Mode644);
    AddScript(tar, "usr/lib/systemd/system/webdevkit-network@.service", "webdevkit-network@.service", Mode644);
    AddScript(tar, "usr/lib/systemd/system/webdevkit-backup.socket", "webdevkit-backup.socket", Mode644);
    AddScript(tar, "usr/lib/systemd/system/webdevkit-backup@.service", "webdevkit-backup@.service", Mode644);
    AddScript(tar, "usr/lib/systemd/system/pi-backup.service", "pi-backup.service", Mode644);
    AddScript(tar, "usr/lib/systemd/system/pi-alerts.service", "pi-alerts.service", Mode644);
    AddScript(tar, "usr/lib/systemd/system/pi-alerts.timer", "pi-alerts.timer", Mode644);
    AddScript(tar, "usr/lib/systemd/system/pi-updates.service", "pi-updates.service", Mode644);
    AddScript(tar, "usr/lib/systemd/system/pi-updates.timer", "pi-updates.timer", Mode644);
    AddScript(tar, "usr/lib/systemd/system/pi-firewall.service", "pi-firewall.service", Mode644);
    AddScript(tar, "usr/lib/systemd/system/pi-blocker.service", "pi-blocker.service", Mode644);
    AddScript(tar, "usr/lib/systemd/system/pi-pins.service", "pi-pins.service", Mode644);
    AddScript(tar, "usr/lib/systemd/system/pi-backup.timer", "pi-backup.timer", Mode644);
    AddScript(tar, "usr/lib/sysusers.d/dotnet-linux-utils.conf", "sysusers.conf", Mode644);
    AddScript(tar, PamFile, "webdevkit.pam", Mode644);
});

string control = File.ReadAllText(Path.Combine(ScriptDir(), "control"))
    .ReplaceLineEndings("\n")
    // Debian sorts 1.0.0~beta before 1.0.0, as .NET does with 1.0.0-beta.
    .Replace("{version}", version.Replace('-', '~'))
    .Replace("{architecture}", architecture)
    .Replace("{size}", ((app.Length + configuration.Length + webSize) / 1024 + 1).ToString());

byte[] controlArchive = TarGz(tar =>
{
    AddFile(tar, "control", Encoding.UTF8.GetBytes(control), Mode644);
    AddScript(tar, "postinst", "postinst", Mode755);
    AddScript(tar, "prerm", "prerm", Mode755);
    // Makes dpkg keep local edits to these files when upgrading.
    AddFile(tar, "conffiles", Encoding.UTF8.GetBytes($"/{AppDir}/configuration.json\n/{PamFile}\n/{ProfileScript}\n"), Mode644);
});

// A .deb is an "ar" archive with exactly these three members, in this order.
using var output = File.Create(outputPath);
output.Write("!<arch>\n"u8);
AddMember(output, "debian-binary", "2.0\n"u8);
AddMember(output, "control.tar.gz", controlArchive);
AddMember(output, "data.tar.gz", data);
return 0;

static string ScriptDir([CallerFilePath] string path = "") => Path.GetDirectoryName(path)!;

static byte[] TarGz(Action<TarWriter> write)
{
    var buffer = new MemoryStream();
    using (var gzip = new GZipStream(buffer, CompressionLevel.Optimal))
    using (var tar = new TarWriter(gzip, TarEntryFormat.Gnu))
    {
        AddDirectories(tar, "");
        write(tar);
    }
    return buffer.ToArray();
}

static void AddDirectories(TarWriter tar, params string[] names)
{
    foreach (string name in names)
        tar.WriteEntry(new GnuTarEntry(TarEntryType.Directory, name == "" ? "./" : $"./{name}/") { Mode = Mode755 });
}

static void AddFile(TarWriter tar, string name, byte[] content, UnixFileMode mode) =>
    tar.WriteEntry(new GnuTarEntry(TarEntryType.RegularFile, $"./{name}")
    {
        Mode = mode,
        DataStream = new MemoryStream(content)
    });

static void AddFolder(TarWriter tar, string name, string folder)
{
    AddDirectories(tar, name);
    foreach (string file in Directory.EnumerateFiles(folder).Order(StringComparer.Ordinal))
    {
        // The program is the only file without an extension.
        var mode = Path.HasExtension(file) ? Mode644 : Mode755;
        AddFile(tar, $"{name}/{Path.GetFileName(file)}", File.ReadAllBytes(file), mode);
    }
    foreach (string inner in Directory.EnumerateDirectories(folder).Order(StringComparer.Ordinal))
        AddFolder(tar, $"{name}/{Path.GetFileName(inner)}", inner);
}

static void AddCommand(TarWriter tar, string command, string module) =>
    AddFile(tar, $"usr/bin/{command}",
        Encoding.UTF8.GetBytes($"#!/bin/sh\nexec /{AppDir}/DotnetLinuxUtils {module} \"$@\"\n"), Mode755);

// Bash needs LF line endings, which a Windows checkout may not have.
static void AddScript(TarWriter tar, string name, string source, UnixFileMode mode) =>
    AddFile(tar, name,
        Encoding.UTF8.GetBytes(File.ReadAllText(Path.Combine(ScriptDir(), source)).ReplaceLineEndings("\n")), mode);

static void AddMember(Stream output, string name, ReadOnlySpan<byte> content)
{
    long time = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
    output.Write(Encoding.ASCII.GetBytes($"{name,-16}{time,-12}{0,-6}{0,-6}{"100644",-8}{content.Length,-10}`\n"));
    output.Write(content);
    if (content.Length % 2 == 1)
        output.WriteByte((byte)'\n');
}
