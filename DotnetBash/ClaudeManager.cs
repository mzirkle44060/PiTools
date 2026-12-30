using System.Text.Json;
using System.Text.Json.Nodes;

namespace DotnetBash;

/// <param name="Version">Null if Claude Code isn't installed.</param>
/// <param name="KeyEnding">The last characters of the stored API key, or null if there is none.</param>
/// <param name="SignedIn">Whether it can start working. True with an API key, even if that key turns out to be wrong.</param>
public sealed record ClaudeStatus(string? Version, string? KeyEnding, bool SignedIn);

/// <summary>Installs Claude Code and prepares it for looking after this machine.</summary>
/// <param name="home">The home folder of the person who uses it.</param>
public sealed class ClaudeManager(ICommandRunner runner, string home)
{
    private const string Repository = "https://downloads.claude.ai/claude-code/apt/stable";
    private const string RepositoryKeyUrl = "https://downloads.claude.ai/keys/claude-code.asc";
    // From https://code.claude.com/docs/en/setup. Protects against a wrong or tampered download.
    private const string RepositoryKeyFingerprint = "31DDDE24DDFAB679F42D7BD2BAA929FF1A7ECACE";
    private const string RepositoryKeyPath = "/etc/apt/keyrings/claude-code.asc";
    private const string RepositoryPath = "/etc/apt/sources.list.d/claude-code.list";
    private const string SudoRulePath = "/etc/sudoers.d/zz-dotnet-linux-utils-claude";
    private const string PackagedSettings = "/opt/dotnet-linux-utils/claude/settings.json";

    // Raspberry Pi OS lets one password unlock sudo everywhere for 15 minutes. That would include Claude's screen.
    private const string SudoRule = "# Written by \"claude-pi install\". A password for sudo only counts for the terminal it was typed in.\n"
        + "Defaults timestamp_type=tty\n";

    private string KeyFolder => $"{home}/.config/dotnet-linux-utils";
    private string KeyPath => $"{KeyFolder}/claude-api-key";

    public async Task<ClaudeStatus> GetStatusAsync(CancellationToken cancellationToken = default)
    {
        if (!await IsInstalledAsync(cancellationToken))
            return new ClaudeStatus(null, null, false);
        var version = await runner.RunAsync("claude", ["--version"], cancellationToken: cancellationToken);
        string? key = File.Exists(KeyPath) ? (await File.ReadAllTextAsync(KeyPath, cancellationToken)).Trim() : null;
        bool signedIn = key is not null
            || (await runner.RunAsync("claude", ["auth", "status"], cancellationToken: cancellationToken)).Success;
        return new ClaudeStatus(version.StandardOutput.Split(' ')[0].Trim(), key?[^4..], signedIn);
    }

    public async Task<bool> IsInstalledAsync(CancellationToken cancellationToken = default) =>
        (await runner.RunScriptAsync("command -v claude", [], cancellationToken: cancellationToken)).Success;

    /// <summary>Whether a password for sudo only counts for the terminal it was typed in.</summary>
    public bool KeepsSudoApart => File.Exists(SudoRulePath);

    /// <summary>
    /// Makes a password for sudo only count for the terminal it was typed in, so that it doesn't also unlock sudo for Claude.
    /// </summary>
    public async Task KeepSudoApartAsync(CancellationToken cancellationToken = default)
    {
        // Checked first, because sudo stops working altogether with a mistake in its rules.
        await RunAsync("Checking the rule for sudo", ["visudo", "-cf", "-"], SudoRule, cancellationToken);
        await RunAsync("Saving the rule for sudo", ["install", "-m", "440", "/dev/stdin", SudoRulePath], SudoRule, cancellationToken);
    }

    /// <summary>Installs Claude Code from Anthropic's package repository, so that it is updated with everything else.</summary>
    public async Task InstallAsync(CancellationToken cancellationToken = default)
    {
        if (!(await runner.RunScriptAsync("command -v curl && command -v gpg", [], cancellationToken: cancellationToken)).Success)
            await RunAsync("Installing what the download needs",
                ["env", "DEBIAN_FRONTEND=noninteractive", "apt-get", "install", "-y", "--no-install-recommends", "curl", "gpg"],
                null, cancellationToken);

        var key = await runner.RunAsync("curl", ["-fsSL", "--proto", "=https", RepositoryKeyUrl], cancellationToken: cancellationToken);
        key.EnsureSuccess("Downloading Anthropic's signing key");
        var details = await runner.RunAsync("gpg", ["--batch", "--show-keys", "--with-colons"],
            cancellationToken: cancellationToken, standardInput: key.StandardOutput);
        details.EnsureSuccess("Checking Anthropic's signing key");
        CheckKey(details.StandardOutput);

        await RunAsync("Saving the signing key", ["install", "-D", "-m", "644", "/dev/stdin", RepositoryKeyPath], key.StandardOutput, cancellationToken);
        await RunAsync("Adding the package repository", ["install", "-m", "644", "/dev/stdin", RepositoryPath],
            $"deb [signed-by={RepositoryKeyPath}] {Repository} stable main\n", cancellationToken);

        await RunAsync("Reading the package list", ["apt-get", "update"], null, cancellationToken);
        await RunAsync("Installing Claude Code",
            ["env", "DEBIAN_FRONTEND=noninteractive", "apt-get", "install", "-y", "claude-code"], null, cancellationToken);
    }

    /// <summary>Removes Claude Code, the stored API key and the changes that installing made. Keeps conversations.</summary>
    public async Task UninstallAsync(CancellationToken cancellationToken = default)
    {
        RemoveKey();
        await RunAsync("Removing Claude Code",
            ["env", "DEBIAN_FRONTEND=noninteractive", "apt-get", "remove", "-y", "claude-code"], null, cancellationToken);
        await RunAsync("Removing its settings", ["rm", "-f", "--", RepositoryPath, RepositoryKeyPath, SudoRulePath], null, cancellationToken);
    }

    /// <summary>Stores an API key that only this account can read. It is used instead of a signed-in Claude account.</summary>
    public void SaveKey(string key)
    {
        if (!key.StartsWith("sk-ant-") || key.Length is < 40 or > 300 || !key.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))
            throw new ArgumentException("That doesn't look like an API key from the Claude Console. Those start with sk-ant-.");
        if (OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException();

        Directory.CreateDirectory(KeyFolder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        RemoveKey();
        using var file = new StreamWriter(new FileStream(KeyPath, new FileStreamOptions
        {
            Mode = FileMode.CreateNew, Access = FileAccess.Write, UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite
        }));
        file.Write(key + "\n");
    }

    /// <summary>Returns false if there was no key.</summary>
    public bool RemoveKey()
    {
        bool exists = File.Exists(KeyPath);
        File.Delete(KeyPath);
        return exists;
    }

    /// <summary>Creates the folder that Claude works in. Returns whether it is new.</summary>
    public bool PrepareFolder()
    {
        bool isNew = !Directory.Exists($"{home}/claude");
        Directory.CreateDirectory($"{home}/claude");
        return isNew;
    }

    /// <summary>Returns the settings to start Claude Code with, on one line.</summary>
    public string GetSettings(string packagedSettings = PackagedSettings)
    {
        var settings = JsonNode.Parse(File.ReadAllText(packagedSettings))!.AsObject();
        // A command and not the key itself, because other users can see what a program was started with.
        if (File.Exists(KeyPath))
            settings["apiKeyHelper"] = $"cat '{KeyPath.Replace("'", "'\\''")}'";
        return settings.ToJsonString(new JsonSerializerOptions { WriteIndented = false });
    }

    /// <param name="details">What gpg says about the downloaded file.</param>
    internal static void CheckKey(string details)
    {
        // The first fingerprint after each "pub" line belongs to that key. Later ones are its subkeys.
        var lines = details.Split('\n').Select(l => l.Split(':')).ToList();
        var fingerprints = lines.Index().Where(l => l.Item[0] == "pub")
            .Select(l => lines.Skip(l.Index).FirstOrDefault(f => f[0] == "fpr" && f.Length > 9)?[9]).ToList();
        if (fingerprints is not [RepositoryKeyFingerprint])
            throw new InvalidOperationException("The downloaded signing key isn't Anthropic's. Nothing was installed.");
    }

    private async Task RunAsync(string action, string[] command, string? standardInput, CancellationToken cancellationToken)
    {
        var result = await runner.RunAsync("sudo", command, TimeSpan.FromMinutes(15), cancellationToken, standardInput);
        result.EnsureSuccess(action);
    }
}
