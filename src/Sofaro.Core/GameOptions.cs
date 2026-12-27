namespace Sofaro.Core;

// A row that somebody else fills, for example what a port needs. Does names what A does, null while there is nothing to do.
public sealed record OwnRow(string Name, string Value, string Help, string? Does);

// The options of one game: every row can be changed by controller, and X makes it automatic again.
// It works on its own copy of the library for the next picture and hands every change on as a function,
// so that it is applied to the newest library.
public sealed class GameOptions
{
    private enum Row { Title, Favourite, Program, Start, Console, Database, Joined, Same, ByItself, Line, Screen, Hdr, Sound, Look, Frame, Pause, Keys, Own, Manual, FindManual, Update, Launcher, Ages, Smaller, Mods, Saves, Hide }

    private static readonly string[] Consoles = ["PC", "Recompilation"], Switch = ["Off", "On"];

    // A port may also stand with the games of the console it was made from.
    private static string[] Shelves(StoredInstallation at) => at is { Source: LibrarySources.Recomp, Console: { } from } && !Consoles.Contains(from) ? [.. Consoles, from] : Consoles;
    private static readonly SettingsView Empty = new(0, [new("", "", "")], 0, new(), false, []);

    private string id; // The one it has now. An import can join the game while its options are open.
    private readonly Action<Func<LibrarySnapshot, LibraryChange>> save;
    private readonly Func<string, string, string> folderTitle; // From a folder and the title that was found there. It must not ask the drive.
    private readonly Action? saves; // Opens the backups of the game. Without it there is no row.
    private readonly (Func<LibrarySnapshot, string, (string Value, string? Name)?> Says, Action Open)? database;
    private OwnRow? own;
    private readonly Action? does;
    private LibrarySnapshot library;
    private (string Installation, string Folder, string[] Programs)? offered; // The installation can move or change behind this screen.
    private Row selected = Row.Title;
    private int candidate;
    private string? same; // The game the player sees in the row "Same game as" while it is selected.
    private bool asked;
    private string? typed;

    public SettingsView View { get; private set; } = Empty;
    public bool Typing => typed != null;

    // What is typed right now. The keyboard on the screen takes it from here and gives it back to Finish.
    public string? Typed => typed;
    public (string Name, int Longest, string Help, string Question) Asks => typing == Row.Line
        ? ("Start options", StartLine.Longest, $"Added to the start of this game, as in Steam: -windowed, or NAME=value %command% -windowed. Without a text nothing is added.", "Keep the old text?")
        : ("Title", LibraryEdits.LongestTitle, "The name Sofaro shows for this game. Its files stay as they are. Without a text the name is chosen automatically.", "Keep the old title?");
    private Row typing;
    private string? refused, wrong; // Why the last line was not taken, and that line.

    // The game was hidden, or it is no longer there. The screen closes.
    public bool Gone { get; private set; }

    // The folder whose programs can be chosen from, for a game that was found in a folder.
    public string? ProgramFolder => Current is { Source: LibrarySources.Local or LibrarySources.Gog } local ? local.Folder : null;

    // The programs of that folder are not known yet, or they belong to another installation or its old folder.
    public bool NeedsPrograms => ProgramFolder != null && Offered(Current!) == null;

    private string[]? Offered(StoredInstallation at) => offered is { } known && known.Installation == at.Id && known.Folder == at.Folder ? known.Programs : null;

    public GameOptions(LibrarySnapshot library, string game, Func<string, string, string> folderTitle, Action<Func<LibrarySnapshot, LibraryChange>> save,
        Action? saves = null, (Func<LibrarySnapshot, string, (string Value, string? Name)?> Says, Action Open)? database = null, (OwnRow Row, Action Does)? own = null)
    {
        (this.own, does) = (own?.Row, own?.Does);
        this.database = database;
        this.saves = saves;
        this.library = library;
        this.folderTitle = folderTitle;
        this.save = save;
        id = library.Resolver()(game);
        Build();
    }

    // After an import, or when a change could not be used as expected.
    public void Update(LibrarySnapshot next)
    {
        if (ReferenceEquals(next, library)) return;
        library = next;
        id = library.Resolver()(id);
        Build();
    }

    // The row has something new to say.
    public void Show(OwnRow next)
    {
        if (own == null || next == own) return;
        own = next;
        Build();
    }

    // What this PC can be set to while the game runs. Asked beside the screen, and without an answer the rows are not there.
    public void OfferPc(IReadOnlyDictionary<string, (string Value, string Name)[]> choices)
    {
        pc = choices;
        Build();
    }
    private IReadOnlyDictionary<string, (string Value, string Name)[]>? pc;

    private static string? PcName(Row row) => row switch { Row.Screen => PcForGame.Screen, Row.Hdr => PcForGame.Hdr, Row.Sound => PcForGame.Sound, _ => null };
    private string? Wanted(string what) => library.Options.FirstOrDefault(o => o.GameId == id && o.Name == what)?.Value;
    // The first one stands for "as it is". A chosen one stays in the list while its screen or its headset is away.
    private string[] PcValues(string what) => [.. new[] { "" }.Concat(pc?.GetValueOrDefault(what)?.Select(one => one.Value) ?? []).Append(Wanted(what) ?? "").Distinct(StringComparer.Ordinal)];

    // What its emulator can do about the look of an old screen. Looked up beside the screen, null takes the rows away.
    public void OfferLook(GameLook? found)
    {
        if (found == look) return;
        look = found;
        Build();
    }
    private GameLook? look;
    // The first one stands for "as for all games". The grid of a handheld is only there or not.
    private string[] LookValues => look?.Grid == true ? ["", TvLookRule.Write(TvLook.Off), TvLookRule.Write(TvLook.Flat)] : ["", TvLookRule.Write(TvLook.Off), TvLookRule.Write(TvLook.Flat), TvLookRule.Write(TvLook.Curved)];
    private static readonly string[] FrameValues = ["", TvLookRule.WriteFrame(false), TvLookRule.WriteFrame(true)];
    // A choice of a newer version counts as none, as it does at the start.
    private string LookNow => TvLookRule.Read(Wanted(TvLookRule.Option)) is not { } own ? "" : look?.Grid == true && own != TvLook.Off ? TvLookRule.Write(TvLook.Flat) : TvLookRule.Write(own);
    private string FrameNow => TvLookRule.ReadFrame(Wanted(TvLookRule.FrameOption)) is { } own ? TvLookRule.WriteFrame(own) : "";

    // The game can stand still while the menu lies over it. General: what the settings say for all games.
    public void OfferPause(bool general)
    {
        pauses = general;
        Build();
    }
    private bool? pauses;
    private static readonly string[] PauseValues = ["", "off", "on"];
    private string PauseNow => GamePause.Read(Wanted(GamePause.Option)) is { } own ? own ? "on" : "off" : "";

    // It may get keys from the controller: it has no guard against cheating. Looked up beside the screen, and without that there is no row.
    public void OfferKeys(Action open)
    {
        openKeys = open;
        Build();
    }
    private Action? openKeys;

    // Its files can be stored smaller, see SmallerRow. Null takes the row away.
    public void OfferSmaller(OwnRow? row, Action press)
    {
        pressSmaller = press;
        if (row == smaller) return;
        smaller = row;
        Build();
    }
    private OwnRow? smaller;
    private Action? pressSmaller;

    // Its mods. Without any there is no row. Problem: they are there, but a change that was cut off could not be taken back yet. LeaveIt: the way out when
    // that never works.
    public void OfferMods(int count, int on, string? problem, Action open, Action? leaveIt = null)
    {
        (mods, openMods, leaveMods) = ((count, on, problem), open, problem == null ? null : leaveIt);
        if (selected == Row.Mods) asked = false;
        Build();
    }
    private (int Count, int On, string? Problem)? mods;
    public bool HasMods => mods != null;
    private Action? openMods, leaveMods;

    // It probably has a newer version. Refuse: the player does not want to hear of this one. Looked for beside the screen, null takes the row away.
    public void OfferUpdate(GameUpdate? found, Action refuse)
    {
        if (found == update) return;
        (update, refuses) = (found, refuse);
        Build();
    }
    private GameUpdate? update;

    // Whose page this is. With an age limit it has only what a child may change. Family: another profile has a limit, so the grown-up can decide about a game.
    // Each of these builds the page anew, because it is made before they are set.
    public PlayerProfile Profile { get; init { field = value; Build(); } } = new("", "");
    public bool Family { get; init { field = value; Build(); } }
    // An emulated game that lies in the folder of another console, and its file says for which one it is. This is the name of that folder.
    public string? OtherFolder { get; init { field = value; Build(); } }
    // From which age it is, as far as anybody knows.
    public int? Age { get; init { field = value; Build(); } }

    // Opens an address of StoreLinks. Without it the row is not there. False: Windows could not open it.
    public Func<string, bool>? OpenLauncher { get; init { field = value; Build(); } }
    private bool notOpened;
    private static readonly string[] AgeValues = ["", AgeRating.Yes, AgeRating.No];
    private Action? refuses;

    // The manuals that lie with the game, the best one first. Looked for beside the screen, and without one there is no row.
    public void OfferManuals(string[] found, Action<string> open)
    {
        (manuals, read, manual) = (found, open, 0);
        Build();
    }
    // One from the internet, see ManualRow. Null takes the row away.
    public void OfferManualSearch(OwnRow? row, bool less, bool more, Action press, Action<int> turn)
    {
        (pressFind, turnFind) = (press, turn);
        var next = row == null ? null : ((OwnRow, bool, bool)?)(row, less, more);
        if (next == find) return;
        find = next;
        Build();
    }
    private (OwnRow Row, bool Less, bool More)? find;
    private Action? pressFind;
    private Action<int>? turnFind;

    private string[] manuals = [];
    private Action<string>? read;
    private int manual;

    public void Offer(string[] found)
    {
        if (Current is { } at) offered = (at.Id, at.Folder, found);
        Build();
    }

    // Values

    private StoredGame? Game => library.Games.FirstOrDefault(g => g.Id == id && !g.Hidden);

    // In the order in which one of them starts without a choice.
    private StoredInstallation[] Installed
    {
        get
        {
            var resolve = library.Resolver();
            // Without the player's choice in front, so the row "Starts from" keeps its order while it is changed.
            return Game == null ? [] : [.. Places.InOrder(library.Installations.Where(i => Places.Counts(i) && resolve(i.GameId) == id), null)];
        }
    }

    // Worked out once for every state of the library.
    private (LibrarySnapshot Of, LibraryPlaces Places, StoredGame[] Joined)? worked;
    private (LibrarySnapshot Of, LibraryPlaces Places, StoredGame[] Joined) Worked
    {
        get
        {
            if (worked is not { } last || !ReferenceEquals(last.Of, library))
            {
                var resolve = library.Resolver();
                // Also what was joined into one of the others.
                var old = library.Aliases.Where(a => a.OldId != id && resolve(a.OldId) == id).Select(a => a.OldId).ToArray();
                var games = old.Length == 0 ? [] : library.Games.ToDictionary(g => g.Id, StringComparer.Ordinal);
                worked = last = (library, new(library), [.. old.Select(o => games.GetValueOrDefault(o)).OfType<StoredGame>()]);
            }
            return last;
        }
    }
    private LibraryPlaces Places => Worked.Places;

    private StoredInstallation? Current => Game is { } game ? Places.InOrder(Installed, game.UserInstallation).FirstOrDefault() : null;

    // Which game of the database it is. Null: its console has no list, or nobody has looked yet.
    private (string Value, string? Name)? Database => Game == null ? null : database?.Says(library, id);

    private string[] Titles(StoredGame game) =>
        [.. new[] { game.Title }.Concat(Installed.Select(i => i.Title)).Concat(Installed.Where(i => i.Folder != "").Select(i => folderTitle(i.Folder, i.Title)))
            .Append(Database?.Name ?? "").Append(game.UserTitle ?? "").Where(t => t != "").Distinct(StringComparer.Ordinal)];

    private StoredGame[] Joined => Worked.Joined;

    private bool Favourite
    {
        get
        {
            var resolve = library.Resolver();
            return library.Lists.Any(entry => entry.List == Profile.Favourites && resolve(entry.GameId) == id);
        }
    }

    private void SetFavourite(bool on) => Save(l => LibraryEdits.Listed(l, id, Profile.Favourites, on));

    // Other games that could be the same one: equal letters and digits, or one name begins with the other.
    // Every title is looked at, and the row asks several times for each picture. So once for every state of the library.
    private StoredGame[] Similar(StoredGame game)
    {
        if (alike is not { } last || !ReferenceEquals(last.Of, library) || last.Game != game) alike = last = (library, game, Alike(game));
        return last.Games;
    }

    private (LibrarySnapshot Of, StoredGame Game, StoredGame[] Games)? alike;

    private StoredGame[] Alike(StoredGame game)
    {
        var own = Plain(game.Shown);
        var resolve = library.Resolver();
        return [.. library.Games.Where(g => g.Id != id && !g.Hidden && resolve(g.Id) == g.Id && Plain(g.Shown) is var other &&
            (other == own || (Math.Min(own.Length, other.Length) >= 5 && (own.StartsWith(other) || other.StartsWith(own)))))
            .OrderBy(g => Math.Abs(Plain(g.Shown).Length - own.Length)).ThenBy(g => g.Shown, StringComparer.Ordinal).Take(20)];
    }

    private static string Plain(string title) => string.Concat(title.ToLowerInvariant().Where(char.IsLetterOrDigit));

    // The program that was found always comes first, then the others in a fixed order, or some could never be reached.
    // One the player chose stays in the list when its file is gone, at the end.
    private string[] Programs(StoredInstallation at) =>
        [.. new[] { Places.Found(at)?.Program }.Concat(Offered(at) ?? []).Append(Places.Chosen(at)?.Program).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase)];

    private Row[] Rows(StoredGame game)
    {
        if (Profile.Limited) return [Row.Favourite, .. manuals.Length > 0 ? new[] { Row.Manual } : []];
        List<Row> rows = [Row.Title, Row.Favourite];
        if (ProgramFolder != null && Programs(Current!).Length > 1) rows.Add(Row.Program);
        if (Installed.Length > 1) rows.Add(Row.Start);
        if (ProgramFolder != null) rows.Add(Row.Console);
        if (OtherFolder != null && Current?.Console != null) rows.Add(Row.ByItself);
        if (Database != null) rows.Add(Row.Database);
        if (Joined.Length > 0) rows.Add(Row.Joined);
        if (Similar(game).Length > 0) rows.Add(Row.Same);
        // The launcher of Epic takes an address and no arguments, and so does Windows for a game of the Xbox app.
        if (Current!.Source is not (LibrarySources.Epic or LibrarySources.Xbox)) rows.Add(Row.Line);
        foreach (var row in new[] { Row.Screen, Row.Hdr, Row.Sound }) if (PcValues(PcName(row)!).Length > 1) rows.Add(row);
        if (look?.Look != null) rows.Add(Row.Look);
        if (look?.Frame != null) rows.Add(Row.Frame);
        if (pauses != null) rows.Add(Row.Pause);
        if (openKeys != null) rows.Add(Row.Keys);
        if (own != null) rows.Add(Row.Own);
        if (manuals.Length > 0) rows.Add(Row.Manual);
        if (find != null) rows.Add(Row.FindManual);
        if (update != null) rows.Add(Row.Update);
        if (OpenLauncher != null && StoreLinks.Page(Current!.Source, Current.SourceKey) != null) rows.Add(Row.Launcher);
        if (Family) rows.Add(Row.Ages);
        if (smaller != null) rows.Add(Row.Smaller);
        if (mods != null) rows.Add(Row.Mods);
        if (saves != null) rows.Add(Row.Saves);
        rows.Add(Row.Hide);
        return [.. rows];
    }

    // Buttons

    public void Move(int step)
    {
        if (Typing || Game is not { } game) return;
        var rows = Rows(game);
        int next = Math.Clamp(Array.IndexOf(rows, selected) + step, 0, rows.Length - 1);
        if (rows[next] == selected) return;
        selected = rows[next];
        (candidate, same) = (0, null);
        (asked, refused, wrong, notOpened) = (false, null, null, false);
        Build();
    }

    private string? StartText => library.Options.FirstOrDefault(o => o.GameId == id && o.Name == StartLine.Option)?.Value;

    public void Change(int step)
    {
        if (Typing || Game is not { } game) return;
        asked = false;
        switch (selected)
        {
            case Row.Title:
                var titles = Titles(game);
                if (Next(titles, game.Shown, step) is { } title) Save(l => LibraryEdits.Title(l, id, title == game.Title ? null : title)); // The found one means automatic.
                break;
            case Row.Favourite:
                SetFavourite(step > 0);
                break;
            case Row.Program when Current is { } at:
                var known = Places.Found(at)?.Program;
                if (Next(Programs(at), Places.Chosen(at)?.Program ?? known, step) is { } program) Save(l => LibraryEdits.Program(l, at.Id, program == known ? null : program, at.Folder));
                break;
            case Row.Start when Current is { } at:
                if (Next([.. Installed.Select(i => i.Id)], at.Id, step) is { } start)
                    Save(l => LibraryEdits.StartFrom(l, id, start));
                break;
            case Row.Console when Current is { } at:
                if (Next(Shelves(at), Places.Shelf(at), step) is { } console) Save(l => LibraryEdits.Console(l, at.Id, console == Places.FoundShelf(at) ? null : console));
                break;
            case Row.Screen or Row.Hdr or Row.Sound:
                string what = PcName(selected)!;
                if (Next(PcValues(what), Wanted(what) ?? "", step) is { } chosen) Save(l => LibraryEdits.Option(l, id, what, chosen));
                break;
            case Row.Look:
                if (Next(LookValues, LookNow, step) is { } looks) Save(l => LibraryEdits.Option(l, id, TvLookRule.Option, looks));
                break;
            case Row.Frame:
                if (Next(FrameValues, FrameNow, step) is { } framed) Save(l => LibraryEdits.Option(l, id, TvLookRule.FrameOption, framed));
                break;
            case Row.Pause:
                if (Next(PauseValues, PauseNow, step) is { } still) Save(l => LibraryEdits.Option(l, id, GamePause.Option, still));
                break;
            case Row.Ages:
                if (Next(AgeValues, Wanted(AgeRating.Option) ?? "", step) is { } allowed) Save(l => LibraryEdits.Option(l, id, AgeRating.Option, allowed));
                break;
            case Row.Manual:
                int other = Math.Clamp(manual + step, 0, manuals.Length - 1);
                if (other == manual) return;
                manual = other;
                Build();
                break;
            case Row.FindManual:
                turnFind!(step);
                break;
            case Row.Same:
                int next = Math.Clamp(candidate + step, 0, Similar(game).Length - 1);
                if (next == candidate) return;
                (candidate, same) = (next, Similar(game)[next].Id);
                Build();
                break;
        }
    }

    // By the names only. Windows would look at the drive for some of them, and this is asked for every picture.
    private static string Inside(string folder, string program) =>
        folder.Length > 0 && program.Length > folder.Length + 1 && program.StartsWith(folder, StringComparison.OrdinalIgnoreCase) && program[folder.Length] is '\\' or '/' ? program[(folder.Length + 1)..] : program;

    private static string? Next(string[] values, string? now, int step)
    {
        int at = Array.IndexOf(values, now), next = Math.Clamp(at + step, 0, values.Length - 1);
        return next == at ? null : values[next];
    }

    public void Accept()
    {
        if (Game is not { } game) return;
        if (typed is { } title)
        {
            typed = null;
            if (typing == Row.Line)
            {
                refused = StartLine.Parse(title).Problem;
                wrong = refused == null ? null : title;
                if (refused == null) Save(l => LibraryEdits.Option(l, id, StartLine.Option, title.Trim()));
                else Build();
            }
            else Save(l => LibraryEdits.Title(l, id, title));
            return;
        }
        switch (selected)
        {
            case Row.Title:
                (typing, typed) = (Row.Title, game.Shown);
                Build();
                break;
            case Row.Line:
                // A refused one is there again: it was long work with a controller.
                (typing, typed, refused, wrong) = (Row.Line, wrong ?? StartText ?? "", null, null);
                Build();
                break;
            case Row.Favourite:
                SetFavourite(!Favourite);
                break;
            case Row.Database:
                database!.Value.Open();
                break;
            case Row.Joined:
                var last = Joined[^1].Id;
                Save(l => LibraryEdits.Separate(l, last));
                break;
            case Row.Same:
                var other = Similar(game)[candidate].Id;
                if (other != same)
                {
                    // The one the player saw is gone. The press was meant for that one, so nobody is joined.
                    same = other;
                    Build();
                    break;
                }
                (candidate, same) = (0, null);
                Save(l => LibraryEdits.Join(l, id, other));
                break;
            case Row.Keys:
                openKeys!();
                break;
            case Row.Own:
                if (own!.Does != null) does!();
                break;
            case Row.Manual:
                read!(manuals[manual]);
                break;
            case Row.FindManual:
                if (find!.Value.Row.Does != null) pressFind!();
                break;
            case Row.Smaller:
                if (smaller!.Does != null) pressSmaller!();
                break;
            case Row.Update:
                refuses!();
                update = null;
                Build();
                break;
            case Row.Launcher when Current is { } at:
                notOpened = !OpenLauncher!(StoreLinks.Page(at.Source, at.SourceKey)!);
                Build();
                break;
            case Row.Mods when asked:
                asked = false;
                Build();
                leaveMods!();
                break;
            case Row.Mods:
                openMods!();
                break;
            case Row.Saves:
                saves!();
                break;
            case Row.Hide when !asked:
                asked = true;
                Build();
                break;
            case Row.Hide:
                Save(l => LibraryEdits.Hide(l, id, true));
                break;
        }
    }

    public void Reset()
    {
        if (Typing || Current is not { } at) return;
        asked = false;
        switch (selected)
        {
            case Row.Title: Save(l => LibraryEdits.Title(l, id, null)); break;
            case Row.Mods when leaveMods != null:
                asked = true;
                Build();
                break;
            case Row.Program: Save(l => LibraryEdits.Program(l, at.Id, null)); break;
            case Row.Start: Save(l => LibraryEdits.StartFrom(l, id, null)); break;
            case Row.Console: Save(l => LibraryEdits.Console(l, at.Id, null)); break;
            case Row.Line: Save(l => LibraryEdits.Option(l, id, StartLine.Option, null)); break;
            case Row.Screen or Row.Hdr or Row.Sound: Save(l => LibraryEdits.Option(l, id, PcName(selected)!, null)); break;
            case Row.Look: Save(l => LibraryEdits.Option(l, id, TvLookRule.Option, null)); break;
            case Row.Frame: Save(l => LibraryEdits.Option(l, id, TvLookRule.FrameOption, null)); break;
            case Row.Pause: Save(l => LibraryEdits.Option(l, id, GamePause.Option, null)); break;
            case Row.Keys: Save(l => LibraryEdits.Option(l, id, PadSetup.Option, null)); break;
        }
    }

    // False: the screen closes.
    public bool Back()
    {
        if (!Typing && !asked) return false;
        typed = null;
        asked = false;
        Build();
        return true;
    }

    // The new title. Empty means automatic.
    public void Finish(string title)
    {
        if (typed == null) return;
        typed = title;
        Accept();
    }

    public void Type(string text)
    {
        if (typed == null || typed.Length + text.Length > Asks.Longest) return;
        typed += text;
        Build();
    }

    public void Erase()
    {
        if (string.IsNullOrEmpty(typed)) return;
        typed = typed[..System.Globalization.StringInfo.ParseCombiningCharacters(typed)[^1]];
        Build();
    }

    private void Save(Func<LibrarySnapshot, LibraryChange> edit)
    {
        var change = edit(library);
        if (change.IsEmpty) { Build(); return; }
        library = library.With(change);
        save(edit);
        Build();
    }

    // Picture

    private void Build()
    {
        if (Game is not { } game || Installed.Length == 0)
        {
            Gone = true;
            return;
        }
        var rows = Rows(game);
        if (!rows.Contains(selected)) selected = rows[^1];
        int at = Array.IndexOf(rows, selected);
        Keep(Similar(game));
        (HintKey, string)[] hints = Typing ? [(HintKey.Accept, "Save"), (HintKey.Back, "Cancel")] : [.. selected switch
        {
            Row.Title => [(HintKey.Change, "Change"), (HintKey.Accept, "Type"), (HintKey.Back, "Back"), (HintKey.Reset, "Automatic")],
            Row.Favourite => [(HintKey.Change, "Change"), (HintKey.Accept, Favourite ? "Remove" : "Add"), (HintKey.Back, "Back")],
            Row.Joined => [(HintKey.Accept, "Separate"), (HintKey.Back, "Back")],
            Row.Same => [(HintKey.Change, "Change"), (HintKey.Accept, "Join"), (HintKey.Back, "Back")],
            Row.Line => [(HintKey.Accept, "Type"), (HintKey.Back, "Back"), (HintKey.Reset, "None")],
            Row.Keys => [(HintKey.Accept, "Open"), (HintKey.Back, "Back"), (HintKey.Reset, "None")],
            Row.Own => [.. own!.Does is { } what ? [(HintKey.Accept, what)] : Array.Empty<(HintKey, string)>(), (HintKey.Back, "Back")],
            Row.Manual => [.. manuals.Length > 1 ? new[] { (HintKey.Change, "Change") } : [], (HintKey.Accept, Say.It("Read")), (HintKey.Back, "Back")],
            Row.FindManual => [.. find is { Less: true } or { More: true } ? new[] { (HintKey.Change, "Change") } : [], .. find!.Value.Row.Does is { } does ? [(HintKey.Accept, does)] : Array.Empty<(HintKey, string)>(), (HintKey.Back, "Back")],
            Row.Smaller => [.. smaller!.Does is { } press ? [(HintKey.Accept, press)] : Array.Empty<(HintKey, string)>(), (HintKey.Back, "Back")],
            Row.Update => [(HintKey.Accept, Say.It("Hide this update")), (HintKey.Back, "Back")],
            Row.Mods => asked ? [(HintKey.Accept, Say.It("Yes")), (HintKey.Back, Say.It("No"))]
                : [(HintKey.Accept, mods!.Value.Problem == null ? Say.It("Open") : Say.It("Look again")), (HintKey.Back, "Back"), .. leaveMods != null ? new[] { (HintKey.Reset, Say.It("Leave it")) } : []],
            Row.Saves or Row.Database or Row.Launcher => [(HintKey.Accept, "Open"), (HintKey.Back, "Back")],
            Row.Hide => [(HintKey.Accept, asked ? "Yes, hide it" : "Hide"), (HintKey.Back, asked ? "No" : "Back")],
            _ => new (HintKey, string)[] { (HintKey.Change, "Change"), (HintKey.Back, "Back"), (HintKey.Reset, "Automatic") }
        }];
        View = new(0, [.. rows.Select(row => Line(row, game))], at, new(), false, hints)
        {
            Heading = "Options", Back = game.Shown, Groups = [game.Shown]
        };
    }

    // An import can bring a nearer name or take one away. The selected row stays on its game.
    private void Keep(StoredGame[] others)
    {
        int at = selected == Row.Same && same != null ? Array.FindIndex(others, other => other.Id == same) : -1;
        candidate = at >= 0 ? at : Math.Min(candidate, Math.Max(0, others.Length - 1));
        if (selected != Row.Same) same = null;
        else if (others.Length > 0) same ??= others[candidate].Id;
    }

    private SettingsLine Line(Row row, StoredGame game)
    {
        var at = Current!;
        switch (row)
        {
            case Row.Title:
                return typed != null && typing == Row.Title ? new("Title", typed + "_", "Empty means automatic.")
                    : Choice("Title", game.Shown, "Left and right show suggestions. Or type one of your own.", Titles(game), game.Shown, game.UserTitle != null);
            case Row.Favourite:
                bool on = Favourite;
                return Choice("Favourite", Switch[on ? 1 : 0], "Favourites are a list of their own on home.", Switch, Switch[on ? 1 : 0], false);
            case Row.Program:
                var now = Places.Chosen(at)?.Program ?? Places.Found(at)?.Program;
                return Choice("Program", string.IsNullOrEmpty(now) ? "None" : Inside(at.Folder, now), "The program that starts the game.",
                    Programs(at), now, Places.Chosen(at)?.Program != null);
            case Row.Start:
                var where = at.Source switch { LibrarySources.Steam => "Steam", LibrarySources.Epic => "Epic Games", LibrarySources.Gog => "GOG", LibrarySources.Xbox => "Xbox", _ => null } is { } store ? store : at.Folder == "" ? at.Title : at.Folder;
                return Choice("Starts from", at.State == InstallState.Offline ? where + " (not connected)" : where,
                    "You have this game more than once. This one starts.", [.. Installed.Select(i => i.Id)], at.Id, game.UserInstallation != null);
            case Row.Console:
                return Choice("Console", Core.Consoles.Shown(Places.Shelf(at) ?? ""), "Where the game stands on the shelf.", Shelves(at), Places.Shelf(at), at.UserConsole != null);
            case Row.ByItself:
                return new(Say.It("Console"), Core.Consoles.Shown(at.Console!), Say.It($"The file itself says so. It lies in the folder \"{OtherFolder}\"."));
            case Row.Database:
                return new("Database", Database!.Value.Value, "Which game it is in the database that texts, play length and videos come from.", Opens: true);
            case Row.Joined:
                return new("Joined with", Joined[^1].Shown, "Both count as one game. Separate them if they are two different games.", Opens: true, Own: true);
            case Row.Line:
                bool launcher = library.Launches.Any(l => l.InstallationId == at.Id && l.Launch.ViaLauncher);
                return new("Start options", typed != null && typing == Row.Line ? typed + "_" : StartText ?? "None", refused != null ? "Not taken over. " + refused
                    : LibraryGames.Emulated(library, id) != null ? "For the emulator, and only for this game. As in Steam, NAME=value %command% -option also sets a variable."
                    : launcher ? "Given to this game by Steam, for example -windowed. Variables do not reach it."
                    : "Added to the start of this game, for example -windowed. As in Steam, NAME=value %command% -windowed also sets a variable.", Opens: true, Own: StartText != null);
            case Row.Screen or Row.Hdr or Row.Sound:
                string what = PcName(row)!;
                var wanted = Wanted(what);
                var name = wanted == null ? "As it is" : pc?.GetValueOrDefault(what)?.FirstOrDefault(one => one.Value == wanted).Name ?? "Not there now";
                return Choice(row switch { Row.Screen => "Resolution", Row.Hdr => "HDR", _ => "Sound output" }, name,
                    "Set before this game starts, and put back when it is over, also after a crash.", PcValues(what), wanted ?? "", wanted != null);
            case Row.Look:
                var shape = TvLookRule.Read(LookNow);
                var seen = (shape ?? look!.Look) switch { TvLook.Off => Say.It("Off"), TvLook.Flat when look!.Grid => Say.It("On"), TvLook.Flat => Say.It("Flat"), _ => Say.It("Curved") };
                return Choice(look!.Grid ? Say.It("Grid of the old screen") : Say.It("Look of an old television"), shape == null ? Say.It($"As for all games: {seen}") : seen,
                    Say.It("Only for this game. A shader you have saved in the emulator itself stays."), LookValues, LookNow, shape != null);
            case Row.Frame:
                var frame = TvLookRule.ReadFrame(FrameNow);
                var stands = (frame ?? look!.Frame) == true ? Say.It("On") : Say.It("Off");
                return Choice(Say.It("Frame of a television"), frame == null ? Say.It($"As for all games: {stands}") : stands,
                    Say.It("The front of a television around the picture. What you change in the menu of RetroArch during such a game is not kept."), FrameValues, FrameNow, frame != null);
            case Row.Pause:
                var holds = GamePause.Read(PauseNow);
                var held = (holds ?? pauses) == true ? Say.It("On") : Say.It("Off");
                return Choice(Say.It("Pause in the menu"), holds == null ? Say.It($"As for all games: {held}") : held,
                    Say.It("Whether this game stands still while Sofaro's menu lies over it. Off is right for a game you play online."), PauseValues, PauseNow, holds != null);
            case Row.Keys:
                var sends = PadSetup.Read(Wanted(PadSetup.Option));
                return new(Say.It("Keys for the controller"), sends?.Preset.Name ?? Say.It("Off"), Say.It("For a game that knows only keyboard and mouse. Not needed where the controller works already: such a game would get both."), Opens: true, Own: sends != null);
            case Row.Own:
                return new(own!.Name, own.Value, own.Help, Opens: own.Does != null);
            case Row.Manual:
                return new(Say.It("Manual"), Path.GetFileNameWithoutExtension(manuals[manual]), manuals.Length == 1 ? Say.It("Lies with the files of this game, or was loaded by you.")
                    : Say.It($"There are {manuals.Length} files to read. Left and right show the others."), Less: manual > 0, More: manual < manuals.Length - 1, Opens: true);
            case Row.FindManual:
                return new(find!.Value.Row.Name, find.Value.Row.Value, find.Value.Row.Help, Less: find.Value.Less, More: find.Value.More, Opens: find.Value.Row.Does != null);
            case Row.Smaller:
                return new(smaller!.Name, smaller.Value, smaller.Help, Opens: smaller.Does != null);
            case Row.Update:
                return new(Say.It("Update"), update!.Row, update.Help, Opens: true);
            case Row.Ages:
                var said = Wanted(AgeRating.Option);
                return Choice(Say.It("For children"), said switch { AgeRating.Yes => Say.It("Always shown"), AgeRating.No => Say.It("Never shown"), _ => Age is { } years ? Say.It($"From {years} years") : Say.It("Not rated") },
                    Say.It("Whether profiles with an age limit see this game. By itself its rating decides, and a game that nobody has rated is not shown."), AgeValues, said ?? "", said != null);
            case Row.Launcher:
                var from = StoreLinks.Name(Current!.Source);
                return new(Say.It($"Open in {from}"), notOpened ? Say.It("Not opened") : "", notOpened ? Say.It($"{from} could not be opened. Is it installed?")
                    : Say.It($"There you update, repair or remove the game. {from} needs a mouse or a keyboard for that, and Sofaro notices by itself what has changed."), Opens: true);
            case Row.Mods:
                var (count, active, trouble) = mods!.Value;
                if (asked) return new(Say.It("Mods"), Say.It("Leave it like this?"), Say.It("Sofaro stops trying to take the change back. The mods stay as they lie now, and you can switch them again."), Opens: true);
                return new(Say.It("Mods"), trouble != null ? Say.It("Not now") : Say.It($"{active} of {count} on"), trouble ?? Say.It("Switch single ones on and off, or keep sets of them."), Opens: true);
            case Row.Saves:
                return new("Saves", "", "The backups of your save, and the way back to one of them.", Opens: true);
            case Row.Same:
                var others = Similar(game);
                return new("Same game as", others[candidate].Shown, "Join both, and Sofaro shows them once and adds up the play time.",
                    Less: candidate > 0, More: candidate < others.Length - 1, Opens: true);
            default:
                return new("Hide this game", "", asked ? "Hide it now? It stays installed. You find it again in the settings, under Library."
                    : "Sofaro no longer shows the game. It stays installed.", Opens: true);
        }
    }

    private static SettingsLine Choice(string name, string value, string help, string[] values, string? now, bool own)
    {
        int at = Array.IndexOf(values, now);
        return new(name, value, help, Less: at > 0, More: at < values.Length - 1, Own: own);
    }
}
