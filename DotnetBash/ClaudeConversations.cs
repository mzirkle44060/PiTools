using System.Text.Json;
using System.Text.Json.Nodes;

namespace DotnetBash;

/// <summary>
/// The conversations with Claude that somebody had on this machine, in the web app or over SSH. Claude Code keeps them in
/// files of its own, whose form can change: what isn't understood is left out.
/// </summary>
public sealed class ClaudeConversations(string home)
{
    private const int MaxShown = 400;
    private const int MaxText = 10_000;

    // Claude Code names the folder after the one that it works in.
    private string Folder => $"{home}/.claude/projects/{string.Concat($"{home}/claude".Select(c => char.IsAsciiLetterOrDigit(c) ? c : '-'))}";

    public IReadOnlyList<ClaudeConversationInfo> List()
    {
        if (!Directory.Exists(Folder))
            return [];
        return new DirectoryInfo(Folder).GetFiles("*.jsonl").Where(f => Guid.TryParseExact(Path.GetFileNameWithoutExtension(f.Name), "D", out _))
            .OrderByDescending(f => f.LastWriteTimeUtc).Take(60)
            .Select(f => (File: f, Title: Read(f.FullName).Select(TitleOf).FirstOrDefault(t => t is not null)))
            // One that was opened and closed without a word.
            .Where(c => c.Title is not null).Take(30)
            .Select(c => new ClaudeConversationInfo(Path.GetFileNameWithoutExtension(c.File.Name), c.Title!, c.File.LastWriteTimeUtc)).ToList();
    }

    /// <summary>Returns the last messages, in the same form in which Claude Code reports new ones.</summary>
    public IReadOnlyList<string> GetHistory(string id)
    {
        string path = $"{Folder}/{id}.jsonl";
        return !File.Exists(path) ? [] : Read(path).Where(IsMessage).TakeLast(MaxShown).Select(line => new JsonObject
        {
            ["type"] = line["type"]!.DeepClone(), ["message"] = Shorten(line["message"]!.DeepClone()), ["parent_tool_use_id"] = null
        }.ToJsonString()).ToList();
    }

    private static IEnumerable<JsonObject> Read(string path)
    {
        // Claude can be writing to it right now.
        using var reader = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
        while (reader.ReadLine() is string line)
        {
            JsonObject? entry = null;
            try
            {
                entry = JsonNode.Parse(line) as JsonObject;
            }
            catch (JsonException)
            {
                // Not finished yet.
            }
            if (entry is not null)
                yield return entry;
        }
    }

    private static bool Is(JsonObject line, string name) => line[name] is JsonValue value && value.TryGetValue(out bool yes) && yes;

    private static bool IsMessage(JsonObject line) =>
        line["type"] is JsonValue type && type.TryGetValue(out string? name) && name is "user" or "assistant"
        && line["message"] is JsonObject && !Is(line, "isSidechain") && !Is(line, "isMeta") && !Is(line, "isCompactSummary");

    private static string? TitleOf(JsonObject line)
    {
        if (!IsMessage(line) || (string?)line["type"] != "user")
            return null;
        string? text = line["message"]!["content"] switch
        {
            JsonValue value when value.TryGetValue(out string? plain) => plain,
            JsonArray parts => parts.OfType<JsonObject>().Where(p => (string?)p["type"] == "text").Select(p => (string?)p["text"]).FirstOrDefault(),
            _ => null
        };
        // Commands such as /clear, and what the program itself adds.
        if (string.IsNullOrWhiteSpace(text) || text.StartsWith('<') || text.StartsWith("[Request interrupted", StringComparison.Ordinal))
            return null;
        text = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return text.Length > 100 ? text[..100] + "…" : text;
    }

    /// <summary>Cuts long texts, which are mostly what commands said, and leaves out pictures.</summary>
    private static JsonNode? Shorten(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject found:
                if (found["type"] is JsonValue type && type.TryGetValue(out string? name) && name == "image")
                    return new JsonObject { ["type"] = "text", ["text"] = "" };
                foreach (string key in found.Select(p => p.Key).ToList())
                    if (Shorten(found[key]) is var shorter && !ReferenceEquals(shorter, found[key]))
                        found[key] = shorter;
                return found;
            case JsonArray list:
                for (int i = 0; i < list.Count; i++)
                    if (Shorten(list[i]) is var shorter && !ReferenceEquals(shorter, list[i]))
                        list[i] = shorter;
                return list;
            case JsonValue value when value.TryGetValue(out string? text) && text.Length > MaxText:
                return text[..MaxText] + "…";
            default:
                return node;
        }
    }
}
