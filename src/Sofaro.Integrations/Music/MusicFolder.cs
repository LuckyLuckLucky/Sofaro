using Sofaro.Core;

namespace Sofaro.Integrations.Music;

// The music of the player on this PC. Only names are read, on a worker. The files themselves are never changed.
public static class MusicFolder
{
    private static readonly string[] Plays = [".mp3", ".ogg", ".wav"], Others = [".m4a", ".aac", ".wma", ".flac", ".opus"];
    private const int Most = 5000;

    // A larger one takes many seconds to load and stays in memory as a whole. That is about three hours of MP3.
    public const long Largest = 200_000_000;

    // The own folder counts as soon as something lies in it. Without that the one of Lumen, if there is one.
    public static MusicFiles Read(string own, Func<string?> lumen)
    {
        var found = Read(own);
        if (found.Count > 0 || lumen() is not { } other) return found;
        return Read(other) is { Count: > 0 } there ? there : found;
    }

    private static MusicFiles Read(string root)
    {
        Dictionary<string, string[]> folders = new(StringComparer.Ordinal);
        int skipped = 0;
        try
        {
            if (!Directory.Exists(root)) return new(root, folders);
            Add("", root, new());
            foreach (var folder in Directory.GetDirectories(root).Order(StringComparer.OrdinalIgnoreCase))
                Add(Path.GetFileName(folder), folder, new() { RecurseSubdirectories = true, MaxRecursionDepth = 3 });
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { } // What was found until then is played.
        return new(root, folders, skipped);

        void Add(string name, string folder, EnumerationOptions how)
        {
            string[] files;
            // One folder that cannot be read costs only its own music.
            try { files = Directory.GetFiles(folder, "*", how); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return; }
            // Lumen keeps the sound of a change between consoles beside the music, with an underscore in front.
            var all = files.Where(file => !Path.GetFileName(file).StartsWith('_')).ToArray();
            skipped += all.Count(file => Others.Contains(Path.GetExtension(file), StringComparer.OrdinalIgnoreCase));
            string[] music = [.. all.Where(file => Plays.Contains(Path.GetExtension(file), StringComparer.OrdinalIgnoreCase)).Order(StringComparer.OrdinalIgnoreCase).Take(Most)];
            if (music.Length > 0) folders[name] = music;
        }
    }
}
