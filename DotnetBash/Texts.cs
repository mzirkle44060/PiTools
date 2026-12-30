using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DotnetBash;

/// <param name="Code">Such as "es".</param>
/// <param name="Name">What its speakers call it.</param>
public sealed record Language(string Code, string Name);

/// <summary>
/// Shows texts in the language of whoever reads them. The code is in English, and the files in the folder Languages have a
/// translation for each English text. A text that they don't have stays in English.
/// </summary>
/// <remarks>
/// Also translates texts that were put together elsewhere, such as "Running for 3d 2h": the files then have the pattern
/// "Running for {0}". So the programs that run as root don't have to know who reads their answers.
/// </remarks>
public sealed partial class Texts
{
    public static readonly IReadOnlyList<Language> Languages =
        [new("en", "English"), new("es", "Español"), new("fr", "Français"), new("de", "Deutsch"), new("ja", "日本語"), new("zh", "中文")];

    private const int MaxRemembered = 5000;

    /// <summary>A text with places such as {0} in it.</summary>
    /// <param name="Fixed">Its longest part without places. Looking for that first is much faster.</param>
    private sealed record Pattern(Regex Regex, string Whole, string Fixed, int[] Places, string Translation);

    private sealed record Catalog(Dictionary<string, string> Texts, List<Pattern> Patterns, DateTimeFormatInfo Dates)
    {
        public ConcurrentDictionary<string, string> Remembered { get; } = [];
    }

    private static readonly ConcurrentDictionary<string, Lazy<Catalog?>> Catalogs = [];

    private readonly string? _language;

    /// <summary>Uses the language of the request that is being answered.</summary>
    public Texts() { }

    /// <summary>Always uses the same language.</summary>
    public Texts(string language) => _language = Find(language)?.Code ?? "en";

    /// <summary>The code of the language in use.</summary>
    public string Code => _language ?? Find(CultureInfo.CurrentUICulture.Name)?.Code ?? "en";

    private Catalog? Current => Code is var code && code == "en" ? null : Catalogs.GetOrAdd(code, c => new(() => Load(c))).Value;

    /// <summary>Returns the language for a code such as "es" or "es-MX", or null.</summary>
    public static Language? Find(string? code) => code is null ? null
        : Languages.FirstOrDefault(l => code.Equals(l.Code, StringComparison.OrdinalIgnoreCase) || code.StartsWith(l.Code + "-", StringComparison.OrdinalIgnoreCase));

    /// <summary>Returns the first language that a browser asks for and that is here.</summary>
    /// <param name="accepted">Its Accept-Language header, such as "es-MX,es;q=0.9,en;q=0.8".</param>
    public static Language Choose(string? accepted) => (accepted ?? "").Split(',')
        .Select(part => part.Split(';'))
        .Select((parts, i) => (Language: Find(parts[0].Trim()), i, Weight: parts.Length > 1 && parts[1].Trim() is ['q', '=', .. var q]
            && double.TryParse(q, CultureInfo.InvariantCulture, out double weight) ? weight : 1))
        .Where(l => l.Language is not null && l.Weight > 0).OrderByDescending(l => l.Weight).ThenBy(l => l.i).FirstOrDefault().Language ?? Languages[0];

    /// <summary>Translates a finished text.</summary>
    public string this[string? english] => string.IsNullOrWhiteSpace(english) ? english ?? "" : Current is { } catalog ? Translate(catalog, english) : english;

    /// <summary>Translates a text and then fills in its places, which stay as they are.</summary>
    public string F(FormattableString english) => Fill(english, encode: false);

    /// <summary>The same for a text with HTML in it. What is filled in can't bring HTML of its own.</summary>
    public string HtmlText(FormattableString english) => Fill(english, encode: true);

    /// <param name="format">In English, such as "MMM d, HH:mm". The files have each language's own order.</param>
    public string Date(DateTimeOffset time, string format) => Current is { } catalog
        ? time.ToLocalTime().ToString(catalog.Texts.GetValueOrDefault("@" + format, format), catalog.Dates)
        : time.ToLocalTime().ToString(format, CultureInfo.InvariantCulture);

    private string Fill(FormattableString english, bool encode)
    {
        var catalog = Current;
        // The key has {0} where the code has {0:N0}.
        string key = PlaceFormat().Replace(english.Format, "{$1}");
        string[] values = new string[english.ArgumentCount];
        foreach (Match place in PlaceFormat().Matches(english.Format))
        {
            int number = int.Parse(place.Groups[1].ValueSpan, CultureInfo.InvariantCulture);
            string value = string.Format(CultureInfo.InvariantCulture, $"{{0{place.Groups[2].Value}}}", english.GetArgument(number));
            values[number] = catalog is null ? value : LocalizeUnits(catalog, value);
            if (encode)
                values[number] = WebUtility.HtmlEncode(values[number]);
        }
        return PutIn(catalog?.Texts.GetValueOrDefault(key) ?? key, values);
    }

    private static string Translate(Catalog catalog, string english)
    {
        if (catalog.Texts.TryGetValue(english, out string? exact))
            return exact;
        if (catalog.Remembered.TryGetValue(english, out string? known))
            return known;
        string translated = TranslateParts(catalog, english);
        // Texts with changing numbers in them would add up.
        if (catalog.Remembered.Count >= MaxRemembered)
            catalog.Remembered.Clear();
        return catalog.Remembered[english] = translated;
    }

    private static string TranslateParts(Catalog catalog, string english)
    {
        foreach (var pattern in catalog.Patterns)
        {
            if (!english.Contains(pattern.Fixed, StringComparison.Ordinal) || pattern.Regex.Match(english) is not { Success: true } match)
                continue;
            // "Updating {0}" isn't about all of "Updating web failed. The reason.", which is more than one sentence.
            if (!pattern.Whole.Contains(". ") && match.Groups.Values.Skip(1).Any(g => g.Value.Contains(". ")))
                continue;
            string[] values = new string[pattern.Places.Max() + 1];
            for (int i = 0; i < pattern.Places.Length; i++)
                values[pattern.Places[i]] = TranslateValue(catalog, match.Groups[i + 1].Value);
            return PutIn(pattern.Translation, values);
        }
        // Several texts after each other: lines, then sentences, then lists.
        foreach (string separator in (ReadOnlySpan<string>)["\n", ". ", ", "])
        {
            if (!english.Contains(separator, StringComparison.Ordinal))
                continue;
            string[] parts = english.Split(separator);
            for (int i = 0; i < parts.Length; i++)
            {
                // A sentence is known with its full stop.
                string part = separator == ". " && i < parts.Length - 1 ? parts[i] + "." : parts[i];
                parts[i] = string.IsNullOrWhiteSpace(part) ? part : Translate(catalog, part);
            }
            return separator switch
            {
                ", " => string.Join(catalog.Texts.GetValueOrDefault("@, ", separator), parts),
                // Languages such as Japanese have no space after a full stop.
                ". " => string.Concat(parts.Select((part, i) => i == parts.Length - 1 || part.EndsWith('。') ? part : part + " ")),
                _ => string.Join(separator, parts)
            };
        }
        return LocalizeUnits(catalog, english);
    }

    // A single word can be a name that somebody chose, which only looks like one of the texts.
    private static string TranslateValue(Catalog catalog, string value) =>
        value.Contains(' ') ? Translate(catalog, value) : LocalizeUnits(catalog, value);

    /// <summary>Durations such as "3d 2h".</summary>
    private static string LocalizeUnits(Catalog catalog, string value) => !Duration().IsMatch(value) ? value
        : DurationPart().Replace(value, part => part.Groups[1].Value + catalog.Texts.GetValueOrDefault("@unit " + part.Groups[2].Value, part.Groups[2].Value));

    private static string PutIn(string text, string[] values)
    {
        var result = new StringBuilder(text.Length + 32);
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c is '{' or '}' && i + 1 < text.Length && text[i + 1] == c)
            {
                result.Append(c);
                i++;
            }
            else if (c == '{' && text.IndexOf('}', i) is var end and > 0 && int.TryParse(text.AsSpan(i + 1, end - i - 1), NumberStyles.None, CultureInfo.InvariantCulture, out int number))
            {
                result.Append(number < values.Length ? values[number] : "");
                i = end;
            }
            else
                result.Append(c);
        }
        return result.ToString();
    }

    private static Catalog? Load(string code)
    {
        using var file = typeof(Texts).Assembly.GetManifestResourceStream($"Languages.{code}.json");
        if (file is null || JsonSerializer.Deserialize<Dictionary<string, string>>(file) is not { } texts)
            return null;
        // The most exact pattern first.
        var patterns = texts.Where(t => t.Key[0] != '@' && Place().IsMatch(t.Key)).Select(t =>
        {
            string[] parts = Place().Split(t.Key).Where((_, i) => i % 2 == 0).Select(p => p.Replace("{{", "{").Replace("}}", "}")).ToArray();
            int[] places = [.. Place().Matches(t.Key).Select(m => int.Parse(m.Groups[1].ValueSpan, CultureInfo.InvariantCulture))];
            var regex = new Regex($@"\A{string.Join("(.*?)", parts.Select(Regex.Escape))}\z", RegexOptions.Singleline | RegexOptions.CultureInvariant);
            return (Pattern: new Pattern(regex, t.Key, parts.MaxBy(p => p.Length)!, places, t.Value), Length: parts.Sum(p => p.Length));
        }).OrderByDescending(p => p.Length).Select(p => p.Pattern).ToList();

        var dates = (DateTimeFormatInfo)CultureInfo.InvariantCulture.DateTimeFormat.Clone();
        string[] Names(string key) => texts[key].Split('|');
        dates.MonthNames = dates.MonthGenitiveNames = [.. Names("@months"), ""];
        dates.AbbreviatedMonthNames = dates.AbbreviatedMonthGenitiveNames = [.. Names("@short months"), ""];
        dates.DayNames = Names("@days");
        dates.AbbreviatedDayNames = Names("@short days");
        return new Catalog(texts, patterns, dates);
    }

    [GeneratedRegex(@"(?<!\{)\{(\d+)((?:,-?\d+)?(?::[^{}]*)?)\}")]
    private static partial Regex PlaceFormat();

    [GeneratedRegex(@"(?<!\{)\{(\d+)\}")]
    private static partial Regex Place();

    [GeneratedRegex(@"^\d+[dhms](?: \d+[hms])?$")]
    private static partial Regex Duration();

    [GeneratedRegex(@"(\d+)([dhms])")]
    private static partial Regex DurationPart();
}
