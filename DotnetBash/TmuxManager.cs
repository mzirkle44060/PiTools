using System.Text.RegularExpressions;

namespace DotnetBash;

/// <param name="Group">The heading to list it under.</param>
/// <param name="Keys">What to press, such as "Alt+Up", after the prefix if there is one.</param>
/// <param name="Description">What it does, in plain words.</param>
/// <param name="Note">tmux's own description.</param>
/// <param name="NeedsPrefix">Whether the prefix (usually Ctrl+B) comes first.</param>
/// <param name="Common">Whether it is one of the few to learn first.</param>
public sealed record TmuxKey(string Group, string Keys, string Description, string Note, bool NeedsPrefix, bool Common);

/// <param name="Prefix">The key to press first, such as "Ctrl+B".</param>
public sealed record TmuxKeyList(string Prefix, IReadOnlyList<TmuxKey> Keys);

/// <summary>Reads tmux's settings.</summary>
public sealed partial class TmuxManager(ICommandRunner runner)
{
    public const string ScrollGroup = "While scrolling";

    private static readonly string[] GroupOrder =
        ["Panes", "Windows", "Sessions", "Layouts", "Copy and scroll", ScrollGroup, "Other"];

    // Plainer wording for tmux's own, and which keys to learn first.
    private static readonly Dictionary<string, (string Description, bool Common)> Wording = new()
    {
        ["Split window horizontally"] = ("Split into left and right", true),
        ["Split window vertically"] = ("Split into top and bottom", true),
        ["Zoom the active pane"] = ("Zoom the pane to full screen, and back", true),
        ["Kill the active pane"] = ("Close the pane", true),
        ["Create a new window"] = ("Open a new window", true),
        ["Select the next window"] = ("Go to the next window", true),
        ["Select the previous window"] = ("Go to the previous window", true),
        ["Rename current window"] = ("Rename the window", true),
        ["Kill current window"] = ("Close the window and all its panes", false),
        ["Detach the current client"] = ("Leave tmux; everything keeps running", true),
        ["Rename current session"] = ("Rename the session", false),
        ["Enter copy mode"] = ("Start scrolling back and copying", true),
        ["Enter copy mode and scroll up"] = ("Start scrolling back, one page up", true),
        ["Paste the most recent paste buffer"] = ("Paste what you last copied", true),
        ["List key bindings"] = ("Show tmux's own key list", false),
    };

    // Sets of keys that read better as one line.
    private static readonly (Regex Note, string Keys, string Description, bool Common, int Count)[] Families =
    [
        (PaneDirection(), "Arrow keys", "Move to the pane in that direction", true, 4),
        (PaneResize(), "Arrow keys", "Resize the pane", true, 4),
        (PaneResizeBy5(), "Arrow keys", "Resize the pane in bigger steps", false, 4),
        (ViewDirection(), "Arrow keys", "Move around a window bigger than your screen", false, 4),
        (WindowNumber(), "0-9", "Go to that window number", true, 10),
    ];

    /// <summary>Returns tmux's current keys, including any customized ones, in the order to show them.</summary>
    public async Task<TmuxKeyList> GetKeysAsync(CancellationToken cancellationToken = default)
    {
        var list = await runner.RunAsync("tmux", ["list-keys", "-N"], cancellationToken: cancellationToken);
        list.EnsureSuccess("Reading the tmux keys");
        var mode = await runner.RunAsync("tmux",
            ["start-server", ";", "show-options", "-gwv", "mode-keys"], cancellationToken: cancellationToken);

        return ParseKeys(list.StandardOutput, viKeys: mode.StandardOutput.Trim() == "vi");
    }

    /// <summary>Parses "list-keys -N" output: prefix, key and description, with no prefix if the key works alone.</summary>
    public static TmuxKeyList ParseKeys(string output, bool viKeys)
    {
        string prefix = "Ctrl+B";
        var parsed = new List<(string Key, string Note, bool NeedsPrefix)>();
        foreach (string line in output.Split('\n'))
        {
            var match = KeyLine().Match(line);
            if (!match.Success)
                continue;

            bool needsPrefix = match.Groups["prefix"].Success;
            if (needsPrefix)
                prefix = FriendlyKey(match.Groups["prefix"].Value);
            parsed.Add((match.Groups["key"].Value, match.Groups["note"].Value.TrimEnd(), needsPrefix));
        }

        var keys = new List<TmuxKey>();
        foreach (var family in Families)
        {
            var sets = parsed.Where(k => family.Note.IsMatch(k.Note))
                .GroupBy(k => (Modifiers: Modifiers().Match(k.Key).Value, k.NeedsPrefix))
                .Where(set => set.Count() == family.Count)
                .ToList();
            foreach (var set in sets)
            {
                string note = string.Join(' ', set.Select(k => k.Note));
                keys.Add(new TmuxKey(GroupOf(set.First().Note), FriendlyModifiers(set.Key.Modifiers) + family.Keys,
                    family.Description, note, set.Key.NeedsPrefix, family.Common));
                parsed.RemoveAll(set.Contains);
            }
        }

        foreach (var (key, note, needsPrefix) in parsed)
        {
            var (description, common) = Wording.GetValueOrDefault(note, (note, false));
            keys.Add(new TmuxKey(GroupOf(note), FriendlyKey(key), description, note, needsPrefix, common));
        }

        keys.AddRange(ScrollKeys(viKeys));
        return new TmuxKeyList(prefix, keys
            .OrderBy(k => Array.IndexOf(GroupOrder, k.Group))
            .ThenByDescending(k => k.Common)
            .ToList());
    }

    // tmux gives these no descriptions, so list-keys -N leaves them out.
    private static TmuxKey[] ScrollKeys(bool vi)
    {
        TmuxKey Key(string keys, string description) => new(ScrollGroup, keys, description, "copy mode", false, false);
        return
        [
            Key("Arrow keys", "Move the cursor, scrolling at the edges"),
            Key("Page Up/Down", "Scroll one page"),
            Key(vi ? "?" : "Ctrl+R", "Search upwards"),
            Key(vi ? "/" : "Ctrl+S", "Search downwards"),
            Key("n", "Repeat the search"),
            Key(vi ? "Space" : "Ctrl+Space", "Start selecting text"),
            Key(vi ? "Enter" : "Alt+W", "Copy the selected text and stop scrolling"),
            Key("q", "Stop scrolling"),
        ];
    }

    private static string GroupOf(string note)
    {
        bool Has(params string[] words) => words.Any(w => note.Contains(w, StringComparison.OrdinalIgnoreCase));

        if (Has("visible part")) return "Other";
        if (Has("layout", "spread panes")) return "Layouts";
        if (Has("copy mode", "paste")) return "Copy and scroll";
        if (Has("pane", "split")) return "Panes";
        if (Has("session", "client")) return "Sessions";
        return Has("window") ? "Windows" : "Other";
    }

    private static string FriendlyKey(string key)
    {
        string modifiers = Modifiers().Match(key).Value;
        string name = key[modifiers.Length..];
        string friendly = name switch
        {
            "DC" => "Delete",
            "IC" => "Insert",
            "PPage" => "Page Up",
            "NPage" => "Page Down",
            "BSpace" => "Backspace",
            "BTab" => "Shift+Tab",
            [>= 'A' and <= 'Z'] when modifiers == "" => $"Shift+{name}",
            [>= 'a' and <= 'z'] when modifiers != "" => name.ToUpperInvariant(),
            _ => name
        };
        return FriendlyModifiers(modifiers) + friendly;
    }

    private static string FriendlyModifiers(string modifiers) =>
        modifiers.Replace("C-", "Ctrl+").Replace("M-", "Alt+").Replace("S-", "Shift+");

    [GeneratedRegex(@"^(?:(?<prefix>\S+)|\s) *(?<key>\S+) +(?<note>\S.*)$")]
    private static partial Regex KeyLine();

    // At least one character must follow, so that the "-" key itself isn't taken for a modifier.
    [GeneratedRegex(@"^(?:[CMS]-(?=.))*")]
    private static partial Regex Modifiers();

    [GeneratedRegex(@"^Select the pane (above|below|to the left of|to the right of) the active pane$")]
    private static partial Regex PaneDirection();

    [GeneratedRegex(@"^Resize the pane (up|down|left|right)$")]
    private static partial Regex PaneResize();

    [GeneratedRegex(@"^Resize the pane (up|down|left|right) by 5$")]
    private static partial Regex PaneResizeBy5();

    [GeneratedRegex(@"^Move the visible part of the window (up|down|left|right)$")]
    private static partial Regex ViewDirection();

    [GeneratedRegex(@"^Select window \d$")]
    private static partial Regex WindowNumber();
}
