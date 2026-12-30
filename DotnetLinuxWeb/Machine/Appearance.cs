using System.Text.Json;

namespace DotnetLinuxWeb.Machine;

/// <param name="Id">Names the theme in app.css and in the settings file.</param>
/// <param name="Bar">The color of the menu, which phones also give to their own bar.</param>
public sealed record Theme(string Id, string Name, bool Dark, string Bar);

/// <param name="Id">Names the pictures in wwwroot/icons.</param>
public sealed record AppIcon(string Id, string Name);

/// <summary>
/// How this app looks for everybody who opens it. Belongs to the machine and not to the browser, so that several
/// machines can be told apart.
/// </summary>
/// <param name="stateFolder">Where to remember it, or null to forget it at the next start.</param>
public sealed class Appearance(string? stateFolder, ILogger<Appearance> logger)
{
    /// <summary>Follows the device: the first theme by day, and <see cref="Night"/> when the device is dark.</summary>
    public const string Automatic = "auto";

    // app.css has the colors of each.
    public static readonly IReadOnlyList<Theme> Themes =
    [
        new("classic", "Classic", false, "#052767"),
        new("midnight", "Midnight", true, "#0b1020"),
        new("berry", "Berry", false, "#8f1239"),
        new("forest", "Forest", false, "#14532d"),
        new("arctic", "Arctic", true, "#232a36"),
        new("terminal", "Terminal", true, "#020602"),
        new("contrast", "High contrast", true, "#000000")
    ];

    public static readonly IReadOnlyList<AppIcon> Icons =
    [
        new("pi", "Pi"), new("chip", "Chip"), new("board", "Board"), new("terminal", "Terminal"),
        new("pulse", "Pulse"), new("signal", "Signal"), new("tools", "Tools"), new("robot", "Robot")
    ];

    public static Theme Day => Themes[0];
    public static Theme Night => Themes[1];

    private sealed record Saved(string Theme, string Icon);

    private readonly string? _path = stateFolder is null ? null : Path.Combine(stateFolder, "appearance.json");
    private volatile Saved? _saved;

    /// <summary>The ID of the chosen theme, or <see cref="Automatic"/>.</summary>
    public string Choice => Read().Theme;

    /// <summary>What to show until the browser says whether the device is dark.</summary>
    public Theme Current => Themes.FirstOrDefault(t => t.Id == Choice) ?? Day;

    public string Icon => Read().Icon;

    public void Save(string theme, string icon)
    {
        if (theme != Automatic && Themes.All(t => t.Id != theme) || Icons.All(i => i.Id != icon))
            throw new ArgumentException("There is no such theme or icon.");
        var saved = new Saved(theme, icon);
        if (_path is not null)
        {
            // In one step, so that a power cut leaves either the old or the new one.
            File.WriteAllText(_path + ".new", JsonSerializer.Serialize(saved));
            File.Move(_path + ".new", _path, overwrite: true);
        }
        _saved = saved;
    }

    private Saved Read()
    {
        if (_saved is { } known)
            return known;
        var saved = new Saved(Day.Id, Icons[0].Id);
        try
        {
            if (_path is not null && File.Exists(_path) && JsonSerializer.Deserialize<Saved>(File.ReadAllText(_path)) is { } read)
                // Another version of this app can have had others.
                saved = new Saved(read.Theme == Automatic || Themes.Any(t => t.Id == read.Theme) ? read.Theme : saved.Theme,
                    Icons.Any(i => i.Id == read.Icon) ? read.Icon : saved.Icon);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            logger.LogWarning(ex, "The theme can't be read");
        }
        return _saved = saved;
    }
}
