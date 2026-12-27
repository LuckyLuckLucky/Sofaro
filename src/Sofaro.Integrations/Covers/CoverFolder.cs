using Sofaro.Core;
using Sofaro.Integrations.Lookup;

namespace Sofaro.Integrations.Covers;

// Another program holds this one cover, or the shell is just reading it. That says nothing about the disk or the other covers.
internal sealed class CoverInUseException(Exception inner) : IOException($"A cover is in use: {inner.Message}", inner);

/// <summary>Whether a game has a cover of the player, of Playnite, or one that was found.</summary>
public sealed class CoverPlace(string profile)
{
    private readonly CoverFolder folder = new(profile);
    public bool Has(string id) => folder.Has(id);
}

// The folder the shell reads its covers from: "covers" in the profile, named after the id of the game, png before jpg.
// Saving hears the game and the checksum of a picture right before it is put there.
internal sealed class CoverFolder(string profile, Action<string, string>? saving = null)
{
    // The shell refuses larger files.
    private const long LargestShown = 32 * 1024 * 1024;
    private readonly string folder = Path.Combine(profile, "covers");

    // Whether the shell has something to show. A file that cannot be read right now counts: it may be the player's
    // own picture, and nothing says that it is broken.
    internal bool Has(string id) => Pictures(id).Any(path => File.Exists(path) && !IsBroken(path));

    // Without opening anything: enough to ask for thousands of games at once.
    internal bool Holds(string id) => Pictures(id).Any(File.Exists);

    private string[] Pictures(string id)
    {
        var stem = Path.Combine(folder, CoverPalette.FileStem(id));
        return [stem + ".png", stem + ".jpg"];
    }

    private static bool IsBroken(string path)
    {
        try
        {
            using var file = File.OpenRead(path);
            if (file.Length > LargestShown) return true;
            bool png = path.EndsWith(".png", StringComparison.OrdinalIgnoreCase);
            if (Picture.LooksFine(file, png)) return false;
            file.Position = 0;
            var data = new byte[file.Length];
            file.ReadExactly(data);
            // The shell chooses the decoder by the ending.
            return Picture.IsPng(data) != png || Picture.Check(data) != PictureState.Fine;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
    }

    internal static string Mark(byte[] picture) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(picture));

    // Whether the picture the shell shows is the one with this checksum. It passes over a broken one, too.
    internal bool Is(string id, string mark) => Own(() => Pictures(id).FirstOrDefault(path => File.Exists(path) && !IsBroken(path)) is { } path && Mark(File.ReadAllBytes(path)) == mark);

    // Whether another picture than the one with this checksum lies here too. The shell shows only one of them.
    internal bool Hides(string id, string mark) => Own(() => Pictures(id).Where(File.Exists).Any(path => Mark(File.ReadAllBytes(path)) != mark));

    // For work on a file that is there already.
    private static T Own<T>(Func<T> work)
    {
        try { return work(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { throw new CoverInUseException(error); }
    }

    // Takes away a cover that was found for another game, but never one the player put there: then it has another checksum.
    internal void Forget(string id, string mark) => Own(() =>
    {
        foreach (var path in Pictures(id).Where(File.Exists))
            if (Mark(File.ReadAllBytes(path)) == mark) File.Delete(path);
        return true;
    });

    // False: there is a cover by now. Only a checked picture may come in here. A broken file is replaced and kept
    // beside it, because it may have been the player's own.
    // Instead: the checksum of a cover that gives way. It stays until the new one is there whole.
    // Keep: it is kept beside the new one, as ".doubted". It came from Playnite, which can be gone by now, and that it is wrong is only a guess.
    internal bool Save(string id, byte[] picture, string? instead = null, bool keep = false)
    {
        if (instead != null && !Is(id, instead)) instead = null;
        if (instead == null && Has(id)) return false;
        Directory.CreateDirectory(folder);
        var target = Pictures(id)[Picture.IsPng(picture) ? 0 : 1];
        var part = target + ".part";
        try
        {
            CacheFile.WriteThrough(part, picture);
            // The folder can be written and has room. What fails from here on is a matter of this one cover.
            return Own(() => Put(id, part, target, Mark(picture), instead, keep));
        }
        finally { CacheFile.Remove(part); }
    }

    private const string Doubted = ".doubted";

    private bool Put(string id, string part, string target, string mark, string? instead, bool keep)
    {
        bool taken = File.Exists(target), broken = taken && IsBroken(target);
        // One of the player can lie hidden under the found one.
        if (instead != null && taken && !broken && Mark(File.ReadAllBytes(target)) is var there && there != instead && there != mark) return false;
        // Opened first: when another program holds the old one, everything stays as it was.
        var other = Pictures(id).First(path => path != target);
        using var old = instead != null && File.Exists(other) ? new FileStream(other, FileMode.Open, FileAccess.Read, FileShare.Delete) : null;
        bool gone = old != null && Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(old)) == instead;
        saving?.Invoke(id, mark);
        if (taken && (instead == null || broken)) File.Replace(part, target, target + ".broken");
        else if (taken && keep) File.Replace(part, target, target + Doubted);
        else File.Move(part, target, instead != null);
        if (gone && keep) File.Move(other, other + Doubted, true);
        else if (gone) File.Delete(other);
        return true;
    }
}
