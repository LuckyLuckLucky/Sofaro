namespace Sofaro.Core;

/// <summary>The addresses with which a launcher opens the right page of its own. Sofaro installs and removes nothing itself: that needs an account, and
/// the launcher has it. The same addresses as in Playnite (MIT).</summary>
public static class StoreLinks
{
    // Null: this source is no launcher, or its key is not what it should be. Nothing but plain names gets into an address.
    public static string? Install(string source, string key) => !Plain(source, key) ? null : source switch
    {
        LibrarySources.Steam => $"steam://install/{key}",
        LibrarySources.Epic => "com.epicgames.launcher://store/library",
        LibrarySources.Gog => $"goggalaxy://openGameView/{key}",
        LibrarySources.Xbox => $"ms-windows-store://pdp/?PFN={key}",
        _ => null
    };

    // Where the launcher updates, repairs and removes a game.
    public static string? Page(string source, string key) => !Plain(source, key) ? null : source == LibrarySources.Steam ? $"steam://nav/games/details/{key}" : Install(source, key);

    public static string Name(string source) => source switch { LibrarySources.Steam => "Steam", LibrarySources.Epic => "Epic Games", LibrarySources.Xbox => "Microsoft Store", _ => "GOG Galaxy" };

    private static bool Plain(string source, string key) => key.Length is > 0 and < 200 && key.All(c => source is LibrarySources.Epic or LibrarySources.Xbox ? char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' : char.IsAsciiDigit(c));
}

// A game that is not on this PC and that a launcher can bring.
public sealed record InstallOffer(string Source, string Key, string Title);

/// <summary>The page "Install a game": what was here once, and with a key for Steam everything that the player owns there. A opens the launcher, and Sofaro
/// notices by itself when the game is there. Painted like the settings.</summary>
public sealed class InstallMenu
{
    private const int MostGroups = 7, Least = 40;
    private readonly Settings settings;
    private (string Name, InstallOffer[] Games)[] groups = [];
    private InstallOffer? asked;
    private bool failed, looking = true, key;
    private int group, row;

    public SettingsView View { get; private set; }

    public InstallMenu(Settings settings)
    {
        this.settings = settings;
        View = Build();
    }

    // Before: games of the library that are not installed any more. The same game stands there once.
    public static InstallOffer[] Before(LibrarySnapshot library)
    {
        var resolve = library.Resolver();
        var here = LibraryGames.Here(library);
        var games = library.Games.Where(game => !game.Hidden).ToDictionary(game => game.Id, StringComparer.Ordinal);
        return [.. library.Installations.Where(place => place.State == InstallState.Missing && !here.Contains(resolve(place.GameId)) && StoreLinks.Install(place.Source, place.SourceKey) != null && games.ContainsKey(resolve(place.GameId)))
            .DistinctBy(place => resolve(place.GameId)).Select(place => new InstallOffer(place.Source, place.SourceKey, games[resolve(place.GameId)].Shown))
            .OrderBy(one => one.Title, StringComparer.CurrentCultureIgnoreCase)];
    }

    // Owned: all games at Steam, null while they are being asked for. Here: what is installed is left out. Key: the player gave one, so Steam can be asked.
    public void Take(InstallOffer[] before, InstallOffer[]? owned, IReadOnlySet<string> here, bool key)
    {
        (looking, this.key) = (key && owned == null, key);
        var stood = Selected;
        var steam = (owned ?? []).Where(one => !here.Contains(one.Key)).OrderBy(one => one.Title, StringComparer.CurrentCultureIgnoreCase).ToArray();
        int size = Math.Max(Least, (steam.Length + MostGroups - 1) / MostGroups);
        groups = [.. before.Length == 0 ? [] : new[] { (Say.It("Were here before"), before) }, .. steam.Chunk(size).Select(part => ($"{First(part[0])} – {First(part[^1])}", part))];
        // The selection stays with its game.
        (group, row) = (0, 0);
        for (int g = 0; g < groups.Length && stood != null; g++) if (Array.IndexOf(groups[g].Games, stood) is >= 0 and var at) { (group, row) = (g, at); break; }
        View = Build();

        static string First(InstallOffer one) => one.Title.Length == 0 ? "" : System.Globalization.StringInfo.GetNextTextElement(one.Title).ToUpperInvariant();
    }

    private InstallOffer? Selected => group < groups.Length && row < groups[group].Games.Length ? groups[group].Games[row] : null;

    public void Move(int step)
    {
        int next = Math.Clamp(row + step, 0, View.Lines.Length - 1);
        if (next == row) return;
        row = next;
        View = Build();
    }

    public void Section(int step)
    {
        int next = Math.Clamp(group + step, 0, Math.Max(0, groups.Length - 1));
        if (next == group) return;
        (group, row) = (next, 0);
        View = Build();
    }

    // The game that is to be installed. Null: there is none.
    public InstallOffer? Accept()
    {
        (asked, failed) = (Selected, false);
        View = Build();
        return asked;
    }

    // Windows could not open the launcher.
    public void Fail()
    {
        failed = true;
        View = Build();
    }

    private SettingsLine Line(InstallOffer one)
    {
        var launcher = StoreLinks.Name(one.Source);
        return one == asked ? failed ? new(one.Title, Say.It("Not opened"), Say.It($"{launcher} could not be opened. Is it installed?"), Opens: true)
                : new(one.Title, Say.It($"Goes on in {launcher}"), Say.It("When it is loaded, it appears among your games by itself."), Opens: true)
            : new(one.Title, launcher, Say.It($"{launcher} opens and asks where to put it. It needs a mouse or a keyboard for that. Sofaro never sees your account."), Opens: true);
    }

    private SettingsView Build()
    {
        bool any = groups.Length > 0;
        SettingsLine[] lines = any ? [.. groups[group].Games.Select(Line)] : looking ? [new(Say.It("Looking…"), "", "")]
            : [new(Say.It("Nothing to install"), "", key ? Say.It("Everything you have at Steam is here, or Steam gave no answer.") : Say.It("With a key for Steam all your games there stand here. Settings, Library, Your own keys."))];
        return new(any ? group : 0, lines, row, settings, false, [.. any ? [(HintKey.Accept, Say.It("Install"))] : Array.Empty<(HintKey, string)>(), (HintKey.Back, Say.It("Back")), .. groups.Length > 1 ? [(HintKey.Section, Say.It("Section"))] : Array.Empty<(HintKey, string)>()])
        { Heading = Say.It("Install a game"), Back = "Settings", Groups = any ? [.. groups.Select(one => one.Name)] : [Say.It("Games")] };
    }
}
