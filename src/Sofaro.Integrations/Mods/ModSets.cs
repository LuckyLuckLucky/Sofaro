using System.Text.Json;
using Sofaro.Core;
using Sofaro.Integrations.Lookup;

namespace Sofaro.Integrations.Mods;

// The sets of the player for each game, in Sofaro's own folder. Saved: before the mods of the game were changed for the first time its save was backed
// up, or the player went on without. Moves nothing in a game, see ModSwitch.
public sealed class ModSets(string folder)
{
    internal Func<string, byte[]> Reads { get; init; } = File.ReadAllBytes; // Only a test has another one.
    private sealed record Kept(ModSet[] Sets, bool Saved = false);

    private string FileOf(string game) => Path.Combine(folder, CoverPalette.FileStem(game) + ".json");

    // Known is false when the file is there and could not be read right now. Then nobody may write over it.
    private (Kept Kept, bool Known) Read(string game)
    {
        try
        {
            var data = Bytes(FileOf(game));
            return (JsonSerializer.Deserialize<Kept>(data) is { Sets: not null } kept ? kept with { Sets = [.. kept.Sets.Where(set => set is { Name: not null, On: not null })] } : throw new JsonException(), true);
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { return (new([]), true); }
        catch (JsonException)
        {
            // A damaged one is put aside: perhaps somebody can still read it.
            try { File.Move(FileOf(game), $"{FileOf(game)}.damaged-{Guid.NewGuid():N}"); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return (new([]), false); }
            return (new([]), true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return (new([]), false); }
    }

    // A virus scanner or a backup lets go after a moment.
    private byte[] Bytes(string path)
    {
        for (int tries = 0; ; tries++)
            try { return Reads(path); }
            catch (IOException error) when (tries < 5 && error is not (FileNotFoundException or DirectoryNotFoundException)) { Thread.Sleep(30); }
    }

    public ModSet[] Of(string game) => Read(game).Kept.Sets;
    public bool Saved(string game) => Read(game).Kept.Saved;

    // False: it could not be written.
    public bool Remember(string game) => Change(game, kept => kept with { Saved = true });
    // One with the same name is replaced.
    public bool Save(string game, ModSet set) => Change(game, kept => kept with { Sets = [.. kept.Sets.Where(one => !Same(one, set.Name)), set] });
    public bool Forget(string game, string name) => Change(game, kept => kept with { Sets = [.. kept.Sets.Where(one => !Same(one, name))] });
    private static bool Same(ModSet set, string name) => set.Name.Equals(name, StringComparison.OrdinalIgnoreCase);

    private bool Change(string game, Func<Kept, Kept> change)
    {
        if (Read(game) is not (var kept, true)) return false;
        try
        {
            CacheFile.Write(FileOf(game), change(kept));
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
    }
}
