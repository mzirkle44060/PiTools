namespace DotnetBash;

/// <summary>Searches the systemd journal.</summary>
public sealed class JournalReader(ICommandRunner runner)
{
    // grep exits with 1 for "no matches", so a journalctl failure gets its own code.
    private const string SearchScript = """
        journalctl --no-pager --since="$1" | grep -e "$2"
        status=("${PIPESTATUS[@]}")
        if [ "${status[0]}" -ne 0 ]; then exit 3; fi
        exit "${status[1]}"
        """;

    /// <summary>Returns the matching lines, or an empty string if nothing matched.</summary>
    /// <param name="since">Any time journalctl accepts, such as "1 hour ago" or "yesterday".</param>
    /// <param name="pattern">A grep basic regular expression.</param>
    public async Task<string> SearchAsync(string since, string pattern, CancellationToken cancellationToken = default)
    {
        var result = await runner.RunScriptAsync(SearchScript, [since, pattern], cancellationToken: cancellationToken);
        if (result.ExitCode == 1)
            return string.Empty;

        return result.EnsureSuccess("Searching the journal").StandardOutput;
    }
}
