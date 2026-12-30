using System.Reflection;
using System.Runtime.InteropServices;
using DotnetBash;

public static class VersionInfo
{
    private static readonly Assembly App = typeof(VersionInfo).Assembly;
    private static readonly Assembly[] Libraries = [typeof(BashExecutor).Assembly, typeof(ConsoleBuffer).Assembly];

    /// <summary>One line naming the app and its libraries, shown on every run.</summary>
    public static string Summary => $"{Describe(App)} ({string.Join(", ", Libraries.Select(Describe))})";

    /// <summary>The full list for -v.</summary>
    public static string Details =>
        string.Join(Environment.NewLine, [Describe(App), .. Libraries.Select(Describe), RuntimeInformation.FrameworkDescription]);

    // The build appends the Git commit to the version: 1.0.0+<40 characters>. Show the first 7.
    private static string Describe(Assembly assembly)
    {
        string version = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unknown";
        int commit = version.IndexOf('+');
        if (commit >= 0 && version.Length > commit + 8)
            version = version[..(commit + 8)];
        return $"{assembly.GetName().Name} {version}";
    }
}
