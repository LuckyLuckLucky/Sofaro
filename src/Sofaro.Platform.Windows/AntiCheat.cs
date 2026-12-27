namespace Sofaro.Platform.Windows;

/// <summary>Whether a program against cheating lies in the folder of a game. Such a game is never held still: its guard would take that for an attack.
/// The names are those Lumen 1.5 looks for, and more. Some guards leave no file (Steam's own, for example), so the best known games with one of these
/// are named by their program. Not every guard can be found, and the setting says so.</summary>
public static class AntiCheat
{
    private const int Deepest = 5, Most = 100_000;
    private static readonly string[] Names = ["battleye", "beclient", "beservice", "start_protected_game", "vgc.exe", "vgk.sys", "mhypbase", "mhyprot", "nprotect", "gameguard", "gamemon.des", "xigncode", "xhunter",
        "punkbuster", "pbsvc", "faceit", "neac", "randgrid", "equ8", "blackcipher", "sguard", "hoyokprotect",
        "cs2.exe", "csgo.exe", "dota2.exe", "tf_win64.exe", "overwatch.exe", "wow.exe", "wowclassic.exe", "diablo iv.exe", "robloxplayer", "league of legends.exe", "leagueclient", "valorant", "cod.exe", "fortniteclient",
        "r5apex", "ffxiv_dx11.exe", "gta5.exe", "gta5_enhanced.exe", "rdr2.exe", "destiny2.exe"];

    // True also when nobody can say: the folder cannot be read, or it has more in it than was looked at.
    public static bool Perhaps(string folder, CancellationToken stop)
    {
        if (!Path.IsPathFullyQualified(folder)) return true;
        var open = new Queue<(string Folder, int Depth)>([(folder, 0)]);
        int seen = 0;
        while (open.TryDequeue(out var at))
        {
            try
            {
                foreach (var entry in new DirectoryInfo(at.Folder).EnumerateFileSystemInfos())
                {
                    stop.ThrowIfCancellationRequested();
                    if (++seen > Most || Named(entry.Name)) return true;
                    // A link can lead back to a folder above it.
                    if (at.Depth < Deepest && entry is DirectoryInfo && !entry.Attributes.HasFlag(FileAttributes.ReparsePoint)) open.Enqueue((entry.FullName, at.Depth + 1));
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return true; }
        }
        return false;
    }

    internal static bool Named(string name) => name.Contains("anticheat", StringComparison.OrdinalIgnoreCase) || name.Contains("anti-cheat", StringComparison.OrdinalIgnoreCase) ||
        Names.Any(one => name.StartsWith(one, StringComparison.OrdinalIgnoreCase));
}
