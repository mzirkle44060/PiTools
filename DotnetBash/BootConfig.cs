namespace DotnetBash;

/// <summary>Changes config.txt, which a Raspberry Pi reads when it starts.</summary>
/// <param name="root">Where the system's files are. Only for tests.</param>
internal sealed class BootConfig(ICommandRunner runner, string root = "")
{
    public string FilePath => File.Exists($"{root}/boot/firmware/config.txt")
        ? $"{root}/boot/firmware/config.txt" : $"{root}/boot/config.txt";

    public string Read() => File.Exists(FilePath) ? File.ReadAllText(FilePath) : "";

    /// <param name="change">Makes the new content from the old.</param>
    /// <param name="backup">The end of the name of the copy that is kept from before the first change.</param>
    public async Task EditAsync(Func<string, string> change, string backup, CancellationToken cancellationToken = default)
    {
        string content = await File.ReadAllTextAsync(FilePath, cancellationToken);
        if (content.Contains('\uFFFD'))
            throw new InvalidOperationException($"{FilePath} contains text that isn't UTF-8. Fix that first, by hand.");
        await RunAsync("Backing up the settings", ["cp", "--update=none", "--", FilePath, $"{FilePath}.{backup}"]);
        // Written beside it and then moved, because the Pi doesn't start properly with half a file.
        await RunAsync("Saving the settings", ["tee", "--", $"{FilePath}.new"], change(content));
        await RunAsync("Saving the settings", ["sync", "-f", $"{FilePath}.new"]);
        await RunAsync("Saving the settings", ["mv", "-f", "--", $"{FilePath}.new", FilePath]);

        async Task RunAsync(string action, string[] command, string? standardInput = null) =>
            (await runner.RunAsync("sudo", command, cancellationToken: cancellationToken, standardInput: standardInput)).EnsureSuccess(action);
    }
}
