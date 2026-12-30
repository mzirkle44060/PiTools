namespace DotnetBash;

/// <summary>Writes files for programs that run as root.</summary>
internal static class RootFile
{
    /// <summary>
    /// Replaces a file in one step, so that a power cut leaves either the old or the new one. Makes its folder too.
    /// </summary>
    /// <param name="everybodyReads">If not, only root can read the file and its folder.</param>
    public static void Write(string path, string content, bool everybodyReads = false)
    {
        MakeFolder(Path.GetDirectoryName(path)!, everybodyReads);
        string temporary = $"{path}.new";
        // Left by a program that was stopped halfway, possibly with other rights.
        File.Delete(temporary);
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows())
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite
                | (everybodyReads ? UnixFileMode.GroupRead | UnixFileMode.OtherRead : 0);
        using (var file = new FileStream(temporary, options))
        {
            using var writer = new StreamWriter(file, leaveOpen: true);
            writer.Write(content);
            writer.Flush();
            file.Flush(flushToDisk: true);
        }
        File.Move(temporary, path, overwrite: true);
    }

    public static void MakeFolder(string path, bool everybodyReads = false)
    {
        if (OperatingSystem.IsWindows())
            Directory.CreateDirectory(path);
        else
            Directory.CreateDirectory(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | (everybodyReads
                ? UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute : 0));
    }
}
