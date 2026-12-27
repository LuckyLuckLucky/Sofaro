namespace Sofaro.Core;

// The launchers whose games the player can leave out. The names stand in the settings file.
[Flags]
public enum Launchers { None = 0, Steam = 1, Epic = 2, Gog = 4, Xbox = 8 }

public static class Launcher
{
    // As they stand in the settings, and what the library calls them.
    private static readonly (Launchers Launcher, string Name, string Source)[] All =
        [(Launchers.Steam, "Steam", LibrarySources.Steam), (Launchers.Epic, "Epic Games", LibrarySources.Epic), (Launchers.Gog, "GOG", LibrarySources.Gog), (Launchers.Xbox, "Xbox app and Microsoft Store", LibrarySources.Xbox)];

    public static string? Name(string source) => All.FirstOrDefault(one => one.Source == source).Name;

    // Null: this source is no launcher.
    public static Launchers? Of(string name) => All.FirstOrDefault(one => one.Name == name) is { Launcher: not Launchers.None } found ? found.Launcher : null;

    public static bool Hides(this Settings settings, Launchers launcher) => (settings.HiddenLaunchers & launcher) != 0;

    /// <summary>The library without the installations of these launchers. A game that also lies somewhere else stays, and starts from there. Nothing is taken
    /// out of the file, so everything is back as soon as the launcher is shown again.</summary>
    public static LibrarySnapshot Without(this LibrarySnapshot library, Launchers hidden)
    {
        if (hidden == Launchers.None) return library;
        var sources = All.Where(one => (hidden & one.Launcher) != 0).Select(one => one.Source).ToHashSet(StringComparer.Ordinal);
        return library with { Installations = [.. library.Installations.Where(place => !sources.Contains(place.Source))] };
    }

    /// <summary>The folders of all other games. Ask the whole library, also when a launcher is hidden: its games lie on the disk all the same,
    /// and one of them can lie inside the folder of this game.</summary>
    public static string[] FoldersOfOthers(this LibrarySnapshot whole, string id)
    {
        var resolve = whole.Resolver();
        return [.. whole.Installations.Where(i => i.Source != LibrarySources.Emulated && i.Folder.Length > 0 && resolve(i.GameId) != id).Select(i => i.Folder).Distinct(StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>The library in which this game has the copy that really starts. Everything that belongs to one copy asks here: its saves, its files, its options.
    /// A game that is only there through a hidden launcher keeps that copy, because it was played from there.</summary>
    public static LibrarySnapshot For(this LibrarySnapshot library, Launchers hidden, string id) =>
        hidden != Launchers.None && library.Without(hidden) is var seen && LibraryGames.Shown(seen).Any(game => game.Id == id) ? seen : library;
}
