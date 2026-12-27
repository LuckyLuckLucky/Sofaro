namespace Sofaro.Core;

// How every place of the library starts and where it stands on the shelf. The one answer for the list, the options and the edits.
//
// An entry of games.json never learns where its game is now. The source that finds it does. So a found place remembers which
// entry it stands for, and as long as both belong to the same game:
// - the entry is not shown, unless the found place is only half there,
// - the place starts with what the player wrote into the entry, moved to its own folder, and stands on the entry's console.
// Nothing of that is stored. Apart from each other, both are again what they were.
public sealed class LibraryPlaces
{
    private readonly Dictionary<string, FoundLaunch> found, chosen;
    private readonly Dictionary<string, StoredInstallation> all;
    private readonly HashSet<string> covered, stoodFor;
    private readonly Func<string, string> resolve;
    private readonly LibrarySnapshot library;

    public LibraryPlaces(LibrarySnapshot library)
    {
        this.library = library;
        resolve = library.Resolver();
        all = library.Installations.ToDictionary(i => i.Id, StringComparer.Ordinal);
        found = library.Launches.Where(l => l.Origin == LaunchOrigin.Import).ToDictionary(l => l.InstallationId, l => l.Launch, StringComparer.Ordinal);
        chosen = library.Launches.Where(l => l.Origin == LaunchOrigin.User).ToDictionary(l => l.InstallationId, l => l.Launch, StringComparer.Ordinal);
        var pairs = library.Installations.Select(i => (i.State, Entry: Entry(i)?.Id)).Where(pair => pair.Entry != null).ToArray();
        stoodFor = pairs.Select(pair => pair.Entry!).ToHashSet(StringComparer.Ordinal);
        covered = pairs.Where(pair => pair.State != InstallState.Partial).Select(pair => pair.Entry!).ToHashSet(StringComparer.Ordinal);
    }

    // The entry this place stands for, while both are one game.
    private StoredInstallation? Entry(StoredInstallation place) =>
        place.StandsFor != null && all.GetValueOrDefault(place.StandsFor) is { } entry && resolve(entry.GameId) == resolve(place.GameId) ? entry : null;

    // A found place counts instead of this entry.
    public bool GaveWay(StoredInstallation entry) => covered.Contains(entry.Id);

    // Its game was found, also when it is only half there. So its old folder says nothing about another game.
    public bool HasPlace(StoredInstallation entry) => stoodFor.Contains(entry.Id);

    // What can start now, or could if its drive were there.
    public bool Counts(StoredInstallation place) => !place.Hidden && place.State is InstallState.Ready or InstallState.Offline && !GaveWay(place);

    public FoundLaunch? Chosen(StoredInstallation place) => chosen.GetValueOrDefault(place.Id);

    // Without a choice in Sofaro.
    public FoundLaunch? Found(StoredInstallation place) =>
        Entry(place) is { } entry && (Chosen(entry) ?? found.GetValueOrDefault(entry.Id)) is { } written
            // The folder of an emulated game is that of its file. The emulator of the entry stays where it is.
            ? place.Source == LibrarySources.Emulated ? written : Moved(written, entry.Folder, place.Folder)
            : found.GetValueOrDefault(place.Id);

    // Where the program that starts belongs, so that a running game is recognised.
    public string Folder(StoredInstallation place) =>
        place.Source == LibrarySources.Emulated && Chosen(place) == null && Entry(place) is { Folder.Length: > 0 } entry ? entry.Folder : place.Folder;

    // Not touched by the player at all, so it is only what the search worked out.
    public bool Guessed(StoredInstallation place) => Chosen(place) == null && Entry(place) == null;

    public FoundLaunch? Launch(StoredInstallation place) => Chosen(place) ?? Found(place);

    public string? FoundConsole(StoredInstallation place) => (Entry(place) is { } entry ? entry.UserConsole ?? entry.Console : null) ?? place.Console;
    public string? Console(StoredInstallation place) => (place.UserConsole ?? Neighbour(place)?.UserConsole) is { } said && !(said == PriorGame.Recompilation && place.Source == LibrarySources.Recomp)
        ? said : FoundConsole(place); // "It stands with the ports" says nothing about what a port was made from.

    // Where the game stands: a port with the other ports, whatever it was made from. Console goes on saying that, for its case, its cover and its texts.
    // What the player has chosen, or written into games.json, counts more.
    public string? FoundShelf(StoredInstallation place) => (Entry(place) is { } entry ? entry.UserConsole ?? entry.Console : null) ?? (place.Source == LibrarySources.Recomp ? PriorGame.Recompilation : place.Console);
    public string? Shelf(StoredInstallation place) => place.UserConsole ?? Neighbour(place)?.UserConsole ?? FoundShelf(place);

    // Two sources can find the same folder, and only one of its two places starts. What the player said about the other one holds for both.
    public StoredInstallation? Neighbour(StoredInstallation place) => Neighbours(place).FirstOrDefault();
    public IEnumerable<StoredInstallation> Neighbours(StoredInstallation place) => place.Folder.Length == 0 || place.Source == LibrarySources.Emulated ? []
        : (told ??= library.Installations.Where(i => i.UserConsole != null && i.Folder.Length > 0 && i.Source != LibrarySources.Emulated).ToLookup(i => (resolve(i.GameId), Plain(i.Folder).ToUpperInvariant())))
            is { Count: > 0 } all ? all[(resolve(place.GameId), Plain(place.Folder).ToUpperInvariant())].Where(i => i.Id != place.Id).OrderBy(i => i.Id, StringComparer.Ordinal) : [];

    private ILookup<(string, string), StoredInstallation>? told;

    // Which place starts: the player's choice, then what is ready, then a program the player set, then what was found before an
    // entry that nobody ever checks.
    // The choice can still name a place whose game has moved on. It is followed here, so nobody has to correct it.
    public IEnumerable<StoredInstallation> InOrder(IEnumerable<StoredInstallation> places, string? choice)
    {
        // Asked for every game at the start, and hardly any has a choice.
        if (choice != null) choice = library.Installation(choice)?.Id;
        return places.OrderByDescending(i => choice != null && (i.Id == choice || Entry(i)?.Id == choice)).ThenBy(i => i.State).ThenByDescending(i => Chosen(i) != null)
            // A launcher for recompilations knows the original console, the folder does not.
            .ThenBy(i => i.Source == LibrarySources.File).ThenByDescending(i => i.Source == LibrarySources.Recomp).ThenBy(i => i.Source, StringComparer.Ordinal).ThenBy(i => i.Id, StringComparer.Ordinal);
    }

    // Paths inside the folder of a game move with it, in the program and in the arguments. At the old place they are gone, or
    // another copy.
    public static FoundLaunch Moved(FoundLaunch launch, string from, string to)
    {
        return from.Length == 0 || to.Length == 0 || Plain(from).Equals(Plain(to), StringComparison.OrdinalIgnoreCase) ? launch
            : launch with { Program = There(launch.Program), Arguments = [.. launch.Arguments.Select(There)] };

        string There(string path) => (Plain(path) + '\\').StartsWith(Plain(from) + '\\', StringComparison.OrdinalIgnoreCase) ? Plain(to) + Plain(path)[Plain(from).Length..] : path;
    }

    public static string Plain(string folder) => folder.Replace('/', '\\').TrimEnd('\\');
}
