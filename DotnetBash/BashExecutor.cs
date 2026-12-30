using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace DotnetBash;

/// <summary>
/// Runs Linux programs without letting argument values be interpreted by a shell.
/// </summary>
public sealed class BashExecutor : ICommandRunner
{
    /// <summary>Exit code reported when the program could not be started, as bash does.</summary>
    public const int NotStartedExitCode = 127;

    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromMinutes(2);

    /// <summary>
    /// Runs a program directly. Each argument reaches it exactly as given: spaces, quotes,
    /// $, &amp; and ; have no special meaning.
    /// </summary>
    /// <param name="standardInput">Text to feed the program. Unlike arguments, other users can't see it.</param>
    /// <param name="timeout">Defaults to <see cref="DefaultTimeout"/>. Use Timeout.InfiniteTimeSpan for no limit.</param>
    public async Task<CommandResult> RunAsync(
        string fileName,
        IEnumerable<string> arguments,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default,
        string? standardInput = null)
    {
        var startInfo = StartInfo(fileName, arguments);
        startInfo.RedirectStandardInput = standardInput is not null;
        if (standardInput is not null)
            startInfo.StandardInputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

        using var process = new Process { StartInfo = startInfo };
        try
        {
            process.Start();
        }
        catch (Win32Exception ex)
        {
            return new CommandResult(NotStartedExitCode, string.Empty, ex.Message);
        }

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        stop.CancelAfter(timeout ?? DefaultTimeout);

        // Read both streams at once: a process blocks when either pipe fills up.
        var output = new StringBuilder();
        var error = new StringBuilder();
        try
        {
            await Task.WhenAll(
                ReadAsync(process.StandardOutput, output, stop.Token),
                ReadAsync(process.StandardError, error, stop.Token),
                WriteAsync(process, standardInput, stop.Token),
                process.WaitForExitAsync(stop.Token));
        }
        catch (OperationCanceledException)
        {
            TryKill(process);
            cancellationToken.ThrowIfCancellationRequested();
            return new CommandResult(-1, output.ToString(), error.ToString(), TimedOut: true);
        }

        return new CommandResult(process.ExitCode, output.ToString(), error.ToString());
    }

    /// <summary>
    /// Runs a bash script, for when pipes or other shell features are needed.
    /// Never build the script from input: pass values as arguments and use "$1", "$2"... in the script.
    /// </summary>
    public Task<CommandResult> RunScriptAsync(
        string script,
        IEnumerable<string> arguments,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default) =>
        // A script in source code built on Windows has CRLF line endings, which bash rejects.
        RunAsync("bash", ["-c", script.Replace("\r\n", "\n"), "bash", .. arguments], timeout, cancellationToken);

    public async Task<CommandResult> ReadLinesAsync(
        string fileName, IEnumerable<string> arguments, Action<string> read, CancellationToken cancellationToken)
    {
        using var process = new Process { StartInfo = StartInfo(fileName, arguments) };
        try
        {
            process.Start();
        }
        catch (Win32Exception ex)
        {
            return new CommandResult(NotStartedExitCode, string.Empty, ex.Message);
        }

        var error = new StringBuilder();
        try
        {
            var errors = ReadAsync(process.StandardError, error, cancellationToken);
            // Larger pieces than usual, for output of many thousands of lines.
            using var output = new StreamReader(process.StandardOutput.BaseStream, Encoding.UTF8, false, 128 * 1024);
            while (await output.ReadLineAsync(cancellationToken) is string line)
            {
                read(line);
                // Lines that are there already don't give it a chance to notice this.
                cancellationToken.ThrowIfCancellationRequested();
            }
            await errors;
            await process.WaitForExitAsync(cancellationToken);
        }
        catch
        {
            TryKill(process);
            throw;
        }
        return new CommandResult(process.ExitCode, string.Empty, error.ToString());
    }

    private static ProcessStartInfo StartInfo(string fileName, IEnumerable<string> arguments)
    {
        var startInfo = new ProcessStartInfo(fileName, arguments)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        // Programs translate their output, which would break reading it.
        startInfo.Environment["LC_ALL"] = "C.UTF-8";
        return startInfo;
    }

    private static async Task ReadAsync(StreamReader reader, StringBuilder target, CancellationToken token)
    {
        var buffer = new char[4096];
        int count;
        while ((count = await reader.ReadAsync(buffer, token)) > 0)
        {
            target.Append(buffer, 0, count);
        }
    }

    private static async Task WriteAsync(Process process, string? text, CancellationToken token)
    {
        if (text is null)
            return;
        try
        {
            await process.StandardInput.WriteAsync(text.AsMemory(), token);
            process.StandardInput.Close();
        }
        catch (IOException)
        {
            // It ended without reading everything. Its exit code tells whether that matters.
        }
    }

    private static void TryKill(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or AggregateException)
        {
            // Already gone, or running as root through sudo and not ours to kill.
        }
    }
}
