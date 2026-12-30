using DotnetBash;

public static class TmuxKeysModule
{
    public static async Task<int> ProcessModuleCommandAsync(string[] args)
    {
        if (args is ["--help"])
        {
            DisplayTmuxKeysHelp();
            return 0;
        }

        var (prefix, keys) = await new TmuxManager(new BashExecutor()).GetKeysAsync();
        string search = string.Join(" ", args);
        bool all = search.Equals("all", StringComparison.OrdinalIgnoreCase);

        var shown = search.Length == 0 ? keys.Where(k => k.Common).ToList()
            : all ? keys
            : keys.Where(k => Matches(k, search)).ToList();
        if (shown.Count == 0)
        {
            ConsoleBuffer.WriteBufferLine($"No keys match \"{search}\". Try: tmux-keys all");
            return 1;
        }

        var lines = new List<string>();
        if (shown.Any(k => k.NeedsPrefix))
            lines.Add($"Press {prefix}, let go, then press the key.");

        int width = shown.Max(k => k.Keys.Length);
        foreach (var group in shown.GroupBy(k => (k.Group, k.NeedsPrefix)))
        {
            // A space, because DisplayPagedString drops empty lines.
            lines.Add(" ");
            lines.Add(group.Key.Group.ToUpperInvariant() + (group.Key.NeedsPrefix ? "" : $" (without {prefix})"));
            lines.AddRange(group.Select(k => $"  {k.Keys.PadRight(width)}  {k.Description}"));
        }

        if (search.Length == 0)
        {
            lines.Add(" ");
            lines.Add("More: tmux-keys all, or search with tmux-keys <word>");
        }

        ConsoleBuffer.DisplayPagedString(string.Join('\n', lines), ['\n'], ConsoleBuffer.LinesPerPage);
        return 0;
    }

    private static bool Matches(TmuxKey key, string search) =>
        new[] { key.Group, key.Keys, key.Description, key.Note }
            .Any(text => text.Contains(search, StringComparison.OrdinalIgnoreCase));

    private static void DisplayTmuxKeysHelp()
    {
        ConsoleBuffer.WriteBufferLine("Tmux Keys Usage:");
        ConsoleBuffer.WriteBufferLine("tmux-keys: Show the most useful tmux keys");
        ConsoleBuffer.WriteBufferLine("tmux-keys all: Show every key, grouped by task");
        ConsoleBuffer.WriteBufferLine("tmux-keys <word>: Show the keys that match a word, such as resize or copy");
        ConsoleBuffer.WriteBufferLine("-h, --help: Display this help message");
    }
}
