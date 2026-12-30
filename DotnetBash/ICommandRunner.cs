namespace DotnetBash;

/// <summary>Runs commands. Implement this to test the managers without a real system.</summary>
public interface ICommandRunner
{
    Task<CommandResult> RunAsync(
        string fileName,
        IEnumerable<string> arguments,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default,
        string? standardInput = null);

    Task<CommandResult> RunScriptAsync(
        string script,
        IEnumerable<string> arguments,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Runs a program and passes on each line of its output at once, for output that is too long to keep or never ends.
    /// Canceling stops the program. The result has no output, only errors.
    /// </summary>
    Task<CommandResult> ReadLinesAsync(
        string fileName, IEnumerable<string> arguments, Action<string> read, CancellationToken cancellationToken);
}
