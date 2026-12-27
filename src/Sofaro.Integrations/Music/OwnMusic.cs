namespace Sofaro.Integrations.Music;

// The pieces that come with Sofaro, beside the program like the models.
public static class OwnMusic
{
    private static readonly string Root = Path.Combine(Path.GetDirectoryName(typeof(OwnMusic).Assembly.Location) ?? "", "music");

    // Null: there is no such piece.
    public static string? Find(string name) => Path.Combine(Root, name.ToLowerInvariant() + ".ogg") is var file && name.All(char.IsAsciiLetter) && File.Exists(file) ? file : null;

    // They go round without a seam. A file of the player ends, and the next one follows.
    public static bool Is(string file) => string.Equals(Path.GetDirectoryName(file), Root, StringComparison.OrdinalIgnoreCase);
}
