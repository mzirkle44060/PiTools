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
}
