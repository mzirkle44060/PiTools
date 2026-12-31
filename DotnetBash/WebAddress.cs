namespace DotnetBash;

/// <summary>
/// Where people open the web app. It always answers on its own port, which other Pis and old bookmarks use. If the owner
/// wants that, it also takes the usual ports of websites, so that its address needs no number.
/// </summary>
public static class WebAddress
{
    public const int StandardHttpsPort = 443;
    public const int StandardHttpPort = 80;

    /// <summary>There if the owner wants the usual ports.</summary>
    internal const string WantedPath = "/etc/dotnet-linux-utils/standard-ports";

    // The app makes this file when it got the port, because another program can have been faster.
    private const string FileName = "standard-ports";
    private const string WorkingPath = "/var/lib/webdevkit/" + FileName;

    public static bool StandardWanted => File.Exists(WantedPath);
    public static bool StandardWorks => StandardWanted && File.Exists(WorkingPath);

    /// <summary>Returns the shortest address that works, such as "https://raspberrypi.local".</summary>
    public static string For(string host) => StandardWorks ? $"https://{host}" : $"https://{host}:{WebDevKitManager.HttpsPort}";

    /// <summary>For the web app itself, when it starts.</summary>
    /// <param name="folder">Where it may write.</param>
    public static void Report(string folder, bool works)
    {
        string path = Path.Combine(folder, FileName);
        if (works)
            File.WriteAllText(path, "");
        else
            File.Delete(path);
    }
}
