namespace Sofaro.Platform.Windows;

// Where Discord keeps itself: "app-1.0.9275" for each version, and its updater beside them.
public static class DiscordProgram
{
    // Reads the disk, so not on the thread of the screen. Null: it is not installed.
    public static (string Folder, string Program)? Find(string? local = null)
    {
        var folder = Path.Combine(local ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Discord");
        try
        {
            return Directory.Exists(folder) && Directory.GetDirectories(folder, "app-*")
                .Select(one => (Version: Version.TryParse(Path.GetFileName(one)[4..], out var version) ? version : null, Program: Path.Combine(one, Core.WebApps.DiscordProgram)))
                .Where(one => one.Version != null && File.Exists(one.Program)).OrderByDescending(one => one.Version).Select(one => one.Program).FirstOrDefault() is { } program ? (folder, program) : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
    }
}
