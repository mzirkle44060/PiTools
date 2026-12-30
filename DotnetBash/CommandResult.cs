namespace DotnetBash;

public sealed record CommandResult(
    int ExitCode,
    string StandardOutput,
    string StandardError,
    bool TimedOut = false)
{
    public bool Success => ExitCode == 0 && !TimedOut;

    /// <summary>Returns this result, or throws <see cref="CommandFailedException"/> if the command failed.</summary>
    public CommandResult EnsureSuccess(string action) =>
        Success ? this : throw new CommandFailedException(action, this);
}

public sealed class CommandFailedException(string action, CommandResult result)
    : Exception(Describe(action, result))
{
    public CommandResult Result { get; } = result;

    private static string Describe(string action, CommandResult result)
    {
        string reason = result.TimedOut ? "timed out" : $"failed (exit code {result.ExitCode})";
        // Some tools report errors on standard output.
        string detail = string.IsNullOrWhiteSpace(result.StandardError) ? result.StandardOutput : result.StandardError;
        return string.IsNullOrWhiteSpace(detail) ? $"{action} {reason}." : $"{action} {reason}: {detail.Trim()}";
    }
}
