using System.Text.Json;

namespace Sofaro.Integrations.Emulation;

/// <summary>Games in an archive that their emulator cannot open, unpacked by GameUnpacker into "_unpacked" beside it. The archive stays the game: its row, its hours and its saves
/// belong to it. Only what opens the file of the game takes the one in there. Without that folder everything is as it was before.</summary>
public static class UnpackedGames
{
    // The search for games passes over folders that begin with this sign.
    internal const string Folder = "_unpacked", Note = "sofaro.json", Unfinished = ".unfinished", Before = ".old-";
    internal const int Current = 1;

    // Which archive it was made from, and the file in the folder that the emulator opens.
    internal sealed record Made(int Version, long Size, long Changed, string File);

    public static string PlaceOf(string archive) => Path.Combine(Path.GetDirectoryName(archive)!, Folder, Path.GetFileName(archive));

    /// <summary>What was unpacked from earlier archives of this name. Nobody deletes that, because saves can lie among it, so the player has to know where it is.</summary>
    public static string[] Olds(string archive)
    {
        try
        {
            var place = PlaceOf(archive);
            return Path.GetDirectoryName(place) is { } folder && Directory.Exists(folder)
                ? [.. Directory.GetDirectories(folder).Where(one => one.StartsWith(place + Before, StringComparison.OrdinalIgnoreCase)).Order(StringComparer.OrdinalIgnoreCase)] : [];
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return []; }
    }

    /// <summary>The file that is opened for this game. The same one for everything that was not unpacked, or whose archive is another one by now.</summary>
    public static string File(string game)
    {
        if (EmulationData.Extension(game) is not ("zip" or "7z" or "rar")) return game;
        try
        {
            var place = PlaceOf(game);
            var note = new FileInfo(Path.Combine(place, Note));
            if (!note.Exists || note.Length > 64 * 1024 || JsonSerializer.Deserialize<Made>(System.IO.File.ReadAllBytes(note.FullName)) is not { Version: Current, File: { Length: > 0 } inside } made) return game;
            var archive = new FileInfo(game);
            if (!archive.Exists || archive.Length != made.Size || archive.LastWriteTimeUtc.Ticks != made.Changed) return game;
            var file = Path.GetFullPath(Path.Combine(place, inside));
            return file.StartsWith(Path.GetFullPath(place) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) && System.IO.File.Exists(file) ? file : game;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or ArgumentException or NotSupportedException) { return game; }
    }
}
