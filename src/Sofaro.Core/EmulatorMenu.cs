using System.Globalization;

namespace Sofaro.Core;

// Ready: every game can start. Files: a BIOS file or another one that the emulator needs is not there. Some: only some of its games
// need the missing file.
public enum ConsoleState { Ready, Some, Files, Core, Emulator, Unknown }

// What one console needs, as it is on this PC right now. Missing names files in plain words, Folder is where they belong, null when the
// emulator installs them itself. Kinds: only games with these endings need them.
public sealed record ConsoleCheck(string Console, int Games, ConsoleState State, string? Emulator, string[] Missing, string? Folder = null, string? Core = null, string[]? Kinds = null);

// CanGet: it is not here, and Sofaro can load it from its makers.
public sealed record EmulatorCheck(string Name, string? Program, EmulatorSheet? Sheet = null, bool CanGet = false);

public enum SetupTopic { Questions, Controller, Picture, Language, Shortcuts }

// What Sofaro would change in the settings of one emulator. Known: it has something to change at all. OwnController: the player has set one up, it stays.
// PadByHand: Sofaro cannot set up its controller, and it knows none by itself. Refuses: its licence does not allow it. XboxOnly: what Sofaro knows for its controller fits only one for Xbox. Shortcuts are only there for RetroArch.
public sealed record EmulatorSheet(bool Known, SetupTopic[] Changes, bool OwnController = false, string? Problem = null, bool CanUndo = false, PadShortcuts? Shortcuts = null, bool Refuses = false,
    bool XboxOnly = false, bool PadByHand = false)
{
    // Its shader cache, and its folder for patches or mods.
    public int CacheFiles { get; init; }
    public long CacheBytes { get; init; }
    public string? Patches { get; init; }
    // Only RetroArch.
    public TvLookState? Tv { get; init; }
}

// What the player has asked for, and for which emulator.
public enum EmulatorWork { Look, SetUp, Fill, Undo, ClearCache, OpenPatches, Ask, Get, AskCore, Core, TvLook, TvFrame }

/// <summary>The page "Emulators": which console has what it needs, and which emulators were found. Behind each emulator lies its own page, with what
/// Sofaro sets up in it. Sofaro never brings, copies or names a source for a BIOS file. Painted like the settings.</summary>
public sealed class EmulatorMenu
{
    private static readonly string[] Groups = ["Your consoles", "Emulators"];
    private readonly Settings settings; // The screen of the settings paints this too.
    private ConsoleCheck[]? consoles;
    private EmulatorCheck[] emulators = [];
    private bool failed, again, sure, working;
    private int group, row;
    private string? open; // The emulator whose own page is shown.
    private string? answer; // What came of the last thing the player has asked for.
    private bool playStation;
    private EmulatorOffer? offer; // What the makers of the open one have, once the player has asked.
    private string place = ""; // Where Sofaro puts what it loads.
    private int? percent;
    private EmulatorWork doing;

    public SettingsView View { get; private set; }

    public EmulatorMenu(Settings settings)
    {
        this.settings = settings;
        View = Build();
    }

    // Looked up beside the screen. What lacks something comes first, then the order of the consoles.
    public void Take(ConsoleCheck[] found, EmulatorCheck[] programs)
    {
        failed = again = sure = working = false;
        string? stood = View.Lines[row].Name;
        consoles = [.. found.OrderBy(one => one.State is ConsoleState.Ready ? 1 : 0)];
        emulators = [.. programs.OrderBy(one => one.Program == null).ThenBy(one => one.Name, StringComparer.OrdinalIgnoreCase)];
        if (open != null && Open == null) Leave();
        var lines = Lines();
        // The player copies a file and looks again: the selection stays with its console.
        row = Math.Max(0, Array.FindIndex(lines, line => line.Name == stood));
        View = Build();
    }

    public void Fail()
    {
        (failed, again, sure, working) = (consoles == null, false, false, false);
        View = Build();
    }

    // The player asked for it. Without a word nobody could tell that it looked when nothing has changed.
    public void Again()
    {
        again = true;
        View = Build();
    }

    public void Move(int step) => Select(group, Math.Clamp(row + step, 0, View.Lines.Length - 1));
    public void Section(int step) => Select(Math.Clamp(group + step, 0, Sections.Length - 1), 0);

    private EmulatorCheck? Open => emulators.FirstOrDefault(one => one.Name == open && (one.Sheet != null || one.CanGet));
    private string[] Sections => Open is not { } one ? Groups : one.Sheet?.Shortcuts == null ? [Say.It("On the sofa")] : [Say.It("On the sofa"), Say.It("Shortcuts")];

    // The buttons are named as on the controller in the hand of the player.
    public void Pad(bool ofPlayStation)
    {
        if (playStation == ofPlayStation) return;
        playStation = ofPlayStation;
        View = Build();
    }

    // Null: nothing is to be done now. What changes files is asked for twice.
    public (EmulatorWork Work, string? Emulator)? Accept()
    {
        if (working) return null;
        if (Open is not { } one)
        {
            var lacks = group == 0 && consoles is { } all && row < all.Length ? all[row] : null;
            var name = group == 1 && row < emulators.Length ? emulators[row].Name : lacks is { State: ConsoleState.Emulator } ? lacks.Emulator : null;
            if (emulators.Any(known => known.Name == name && (known.Sheet != null || known.CanGet)))
            {
                (open, group, row, answer, offer) = (name, 0, 0, null, null);
                View = Build();
                return null;
            }
            if (CanGetCore(lacks))
            {
                // The first press asks what it is, the second one loads it.
                var next = offer?.Emulator == lacks!.Core ? EmulatorWork.Core : EmulatorWork.AskCore;
                (working, doing, answer) = (true, next, null);
                View = Build();
                return (next, lacks.Core);
            }
            Again();
            return (EmulatorWork.Look, null);
        }
        if (Rows(one)[row].Work is not { } work) return null;
        // Opening a folder and asking change nothing, and the look is only a choice of Sofaro.
        (sure, working) = work is EmulatorWork.OpenPatches or EmulatorWork.Ask or EmulatorWork.TvFrame || work == EmulatorWork.TvLook && one.Sheet?.Tv?.Block == TvLookBlock.None ? (false, true) : (!sure, sure);
        if (sure) answer = null;
        doing = work;
        View = Build();
        return working ? (work, one.Name) : null;
    }

    private static bool CanGetCore(ConsoleCheck? one) => one is { State: ConsoleState.Core, Emulator: "RetroArch", Core: not null };

    // The folder into which Sofaro loads emulators.
    public void Into(string folder) => place = folder;

    // What the makers have, or why nobody knows.
    public void Take(EmulatorOffer? found, string? problem)
    {
        (offer, answer, working) = (found, problem, false);
        View = Build();
    }

    // How much is loaded, from 0 to 1. Called in every picture.
    public void Loaded(double part)
    {
        int now = (int)Math.Clamp(part * 100, 0, 100);
        if (!working || now == percent) return;
        percent = now;
        View = Build();
    }

    // B stops it. Everything that waits for the internet can wait for ever.
    public bool Loading => working && doing is EmulatorWork.Ask or EmulatorWork.Get or EmulatorWork.AskCore or EmulatorWork.Core && working;

    // Problem says why nothing came of it. Kept: values that the player has changed since, so they stayed.
    public void Answer(EmulatorWork work, string? problem, int kept)
    {
        answer = problem ?? work switch
        {
            EmulatorWork.ClearCache => Say.It("Done. The files are in the recycle bin."),
            EmulatorWork.OpenPatches => Say.It("The folder is open in Windows."),
            EmulatorWork.Get => Say.It("It is here now. Look at \"Set up for the sofa\" next."),
            EmulatorWork.Core => Say.It("The core is here now."),
            EmulatorWork.TvLook or EmulatorWork.TvFrame => Say.It("Seen from the next start of a game."),
            EmulatorWork.Undo when kept == 0 => Say.It("Everything is as it was before."),
            EmulatorWork.Undo => Say.It($"Everything is as it was before, except for {kept} values that were changed since."),
            _ => Say.It("Done. A copy of each file from before is kept.")
        };
        percent = null;
        // What was offered can have been replaced meanwhile. The next press asks again.
        if (work is EmulatorWork.Get or EmulatorWork.Core) offer = null;
        View = Build();
    }

    // False: the whole page closes.
    public bool Back()
    {
        if (open == null)
        {
            if (!working && offer == null) return false;
            if (!working) offer = null;
            View = Build();
            return true;
        }
        if (working) return true;
        if (sure) sure = false;
        else Leave();
        View = Build();
        return true;
    }

    private void Leave()
    {
        (group, row) = (1, Math.Max(0, Array.FindIndex(emulators, one => one.Name == open)));
        (open, answer, sure, offer) = (null, null, false, null);
    }

    // The rows of one emulator, and what A does on them.
    private (SettingsLine Line, EmulatorWork? Work)[] Rows(EmulatorCheck one)
    {
        if (one.Sheet is not { } sheet) return Missing(one);
        if (group == 1) return Shortcuts(sheet.Shortcuts!);
        List<(SettingsLine, EmulatorWork?)> rows = [];
        var setUp = Say.It("Set up for the sofa");
        if (sheet.Refuses) rows.Add((new(setUp, Say.It("Not allowed"), Say.It($"The licence of {one.Name} does not allow settings made by others. Sofaro starts it in fullscreen, the controller you choose once in {one.Name}.")), null));
        else if (!sheet.Known) rows.Add((new(setUp, Say.It("Not needed"), Say.It($"Sofaro starts {one.Name} in fullscreen. It has nothing else to set up.")), null));
        else if (sheet.Problem is { } problem) rows.Add((new(setUp, Say.It("Not now"), problem), null));
        else if (sheet.Changes.Length == 0) rows.Add((new(setUp, Say.It("Done"), sheet.PadByHand ? Say.It($"It opens in fullscreen and asks nothing. The controller you choose once in {one.Name} itself.")
            : Say.It("It opens in fullscreen, asks nothing and knows your controller.")), null));
        else
        {
            var parts = string.Join(", ", sheet.Changes.Distinct().Order().Select(topic => topic switch
            {
                SetupTopic.Questions => Say.It("no questions at the start and the end"),
                SetupTopic.Controller => sheet.XboxOnly ? Say.It("an Xbox controller for the first player") : Say.It("the controller of the first player"),
                SetupTopic.Language => settings.ConsolesSpeak == "" ? Say.It("games in the language of Windows, where they have it")
                    : Say.It($"games in {SettingsValues.Languages.First(one => one.Culture == settings.ConsolesSpeak).Name}, where they have it"),
                _ => Say.It("a sharper picture")
            }));
            var help = Say.It($"Changes the settings of {one.Name}: {parts}.") + " " + (sheet.OwnController ? Say.It("Your own controller setup stays.") + " " : "")
                + (sheet.XboxOnly && sheet.Changes.Contains(SetupTopic.Controller) ? Say.It($"A PlayStation controller you choose once in {one.Name} itself.") + " " : "") + (sheet.PadByHand ? Say.It($"The controller you choose once in {one.Name} itself.") + " " : "") + Say.It("Each file is copied first.");
            rows.Add((new(setUp, Say.It("Not yet"), help), EmulatorWork.SetUp));
        }
        if (sheet.Tv is { } tv) rows.Add(Look(tv));
        if (sheet.Tv?.Frame is { } framed) rows.Add((new(Say.It("Frame of a television"), framed ? Say.It("On") : Say.It("Off"),
            Say.It("The front of a television around the picture. What you change in the menu of RetroArch during such a game is not kept.")), EmulatorWork.TvFrame));
        if (sheet.CanUndo) rows.Add((new(Say.It("Undo Sofaro's settings"), "", Say.It("Takes back what Sofaro has changed here, also the shortcuts. What you have changed since stays.")), EmulatorWork.Undo));
        if (sheet.CacheFiles > 0) rows.Add((new(Say.It("Clear the shader cache"), Size(sheet.CacheBytes),
            Say.It($"Helps when a game shows wrong pictures after an update. {one.Name} makes it again while you play, so games can stutter at first. Goes to the recycle bin.")), EmulatorWork.ClearCache));
        if (sheet.Patches != null) rows.Add((new(Say.It("Open the folder for patches"), "", Say.It("Opens in Windows, over Sofaro. You need a mouse and a keyboard there.")), EmulatorWork.OpenPatches));
        rows.Add((new(Say.It("Folder"), "", one.Program ?? ""), null));
        return [.. rows];
    }

    private (SettingsLine, EmulatorWork?)[] Missing(EmulatorCheck one)
    {
        var get = Say.It("Get it");
        var first = offer == null
            ? (new SettingsLine(get, "", Say.It($"Asks the makers of {one.Name} which version they have. Nothing is loaded yet."), Opens: true), EmulatorWork.Ask)
            : (new SettingsLine(get, Say.It($"Version {offer.Version}, {Size(offer.Size)}"), Say.It($"From {offer.Address.Host}, licence {offer.Licence}.") + " "
                + (offer.Sha256 == null ? Say.It("Its makers name no checksum, so nobody can compare the file.") : Say.It($"Checksum {offer.Sha256[..12]}…, compared after loading."))
                + " " + Say.It("Sofaro never starts it by itself."), Opens: true), EmulatorWork.Get);
        return [(first.Item1, first.Item2), (new(Say.It("Goes to"), "", Path.Combine(place, one.Name)), null)];
    }

    private static (SettingsLine, EmulatorWork?) Look(TvLookState tv)
    {
        var name = Say.It("Look of an old television");
        SettingsLine No(string why) => new(name, Say.It("Not possible"), why);
        return tv.Block switch
        {
            TvLookBlock.NoShaders => (No(Say.It("RetroArch has no shaders yet. Its own menu loads them: Online Updater, then Update Slang Shaders.")), null),
            TvLookBlock.SwitchedOff => (new(name, Say.It("Off"), Say.It("Shaders are still switched off in RetroArch, as after its installation. This switches them on in its settings. They are copied first, and you can undo it here.")), EmulatorWork.TvLook),
            TvLookBlock.Driver => (No(Say.It("RetroArch draws with a driver that shows no shaders.")), null),
            _ => (new(name, tv.Look switch { TvLook.Flat => Say.It("Flat"), TvLook.Curved => Say.It("Curved"), _ => Say.It("Off") },
                Say.It("Games of old consoles get the lines of a television, those of handhelds the grid of their screen. Where you have saved a shader in RetroArch, yours stays.")), EmulatorWork.TvLook)
        };
    }

    private static string Size(long bytes) => bytes < 1 << 20 ? Say.It("Under 1 MB") : bytes < 1L << 30 ? Say.It($"{bytes >> 20} MB") : Say.It($"{bytes / (double)(1L << 30):0.0} GB");

    private (SettingsLine, EmulatorWork?)[] Shortcuts(PadShortcuts all)
    {
        var fill = Say.It("Fill the empty places");
        // The button to hold is no place of its own.
        int empty = all.Fill.Count(one => one.Name != "input_enable_hotkey_btn");
        (SettingsLine, EmulatorWork?) first = all.Block switch
        {
            ShortcutBlock.Driver => (new(fill, Say.It("Not possible"), Say.It("RetroArch uses a controller driver whose buttons Sofaro does not know.")), null),
            ShortcutBlock.Loose => (new(fill, Say.It("Not possible"), Say.It("Your shortcuts work without a button to hold. One for the new ones would change yours too.")), null),
            _ when empty == 0 => (new(fill, Say.It("Done"), Say.It("Every place that Sofaro would fill has a button.")), null),
            _ => (new(fill, Say.It($"{empty} empty"), Say.It("Gives the empty ones a button. What you have set stays, and no button gets a second meaning.")), EmulatorWork.Fill)
        };
        return [first, .. all.All.Where(one => one.Set || all.Fill.Any(fills => PadShortcuts.IsFor(fills.Name, one.Action))).Select(one => (new SettingsLine(one.Action,
            one.Other ? Say.It("Another button") : one.Set ? PadShortcuts.Name(one.Buttons, playStation) : Say.It("Empty"), Say.It("Works while a game runs in RetroArch.")), (EmulatorWork?)null))];
    }

    private void Select(int inside, int at)
    {
        if ((inside, at) == (group, row)) return;
        if (working) return;
        if (open == null) offer = null;
        (group, row, sure, answer) = (inside, inside == group ? at : 0, false, null);
        View = Build();
    }

    private SettingsLine[] Lines()
    {
        if (failed) return [new("Could not be checked", "", "A folder could not be read. Open this page again in a moment.")];
        if (consoles == null) return [new("Looking…", "", "")];
        if (Open is { } one) return [.. Rows(one).Select((line, i) => i != row ? line.Line : working ? line.Line with { Value = percent is { } part ? $"{part} %" : Say.It("Working…") }
            : sure ? line.Line with { Value = Say.It("Press again to do it") } : answer != null ? line.Line with { Help = answer } : line.Line)];
        if (group == 1) return emulators.Length == 0 ? [new("No emulator found", "", "Sofaro looks in the folders \"Emulators\", \"Emulation\" and \"RetroArch\" on every drive.")]
            : [.. emulators.Select(one => new SettingsLine(one.Name, one.Program == null ? "Not found" : "Found", one.Program ?? "Sofaro looks in the folders \"Emulators\" and \"Emulation\" on every drive.", Opens: one.Sheet != null || one.CanGet))];
        if (consoles.Length > 0 && row < consoles.Length && group == 0 && (offer != null || working || answer != null)) return [.. consoles.Select(Line).Select((line, i) => i != row ? line
            : working ? line with { Value = Say.It("Working…") } : offer is { } core ? line with { Value = Say.It($"Press again, {Size(core.Size)}"), Help = Say.It($"The core {core.Emulator} of {core.Version} from {core.Address.Host}, licence {core.Licence}. There is no checksum to compare it with. It goes into your RetroArch.") } : line with { Help = answer! })];
        return consoles.Length == 0 ? [new("No console games yet", "", "They belong into one folder for each console, inside of a folder called \"Emulation\" or \"ROMs\".")]
            : [.. consoles.Select(Line)];
    }

    private static SettingsLine Line(ConsoleCheck one)
    {
        var files = string.Join(" and ", one.Missing);
        var place = one.Folder == null ? "" : $" The folder for it is {one.Folder}.";
        var (value, help) = one.State switch
        {
            ConsoleState.Ready => ("Ready", $"{one.Emulator} has what it needs."),
            ConsoleState.Some => ("Some games lack a file", $"Games that end with {string.Join(" or ", (one.Kinds ?? []).Select(kind => "." + kind))} need {files}.{place} All others are ready."),
            ConsoleState.Files => ("Lacks a file", $"{one.Emulator} needs {files}.{place}"),
            ConsoleState.Core => ("Lacks a core", $"{one.Emulator} has no core for this console. Download the core \"{one.Core}\" in {one.Emulator}."),
            ConsoleState.Emulator => ("No emulator", $"{one.Emulator} is not installed. It starts these games."),
            _ => ("Not possible yet", "Sofaro knows no emulator for this console yet.")
        };
        var games = one.Games == 1 ? "1 game" : $"{one.Games.ToString("N0", CultureInfo.InvariantCulture)} games";
        return new(one.Console, value, $"{games}. {help}");
    }

    private SettingsView Build() => new(group, [.. Lines().Select((line, i) => again && i == row ? line with { Value = "Looking…" } : line)], row, settings, false,
        Open is { } one ? [.. Rows(one)[row].Work == null ? [] : new[] { (HintKey.Accept, Say.It("Choose")) }, (HintKey.Back, "Back"), .. Sections.Length > 1 ? new[] { (HintKey.Section, "Section") } : []]
            : [(HintKey.Accept, group == 1 && row < emulators.Length && (emulators[row].Sheet != null || emulators[row].CanGet) || group == 0 && consoles is { } rows && row < rows.Length && rows[row] is { State: ConsoleState.Emulator } lacks && emulators.Any(known => known.Name == lacks.Emulator && known.CanGet) ? Say.It("Open")
                : group == 0 && consoles is { } cores && row < cores.Length && CanGetCore(cores[row]) ? Say.It("Get the core") : "Look again"), (HintKey.Back, "Back"), (HintKey.Section, "Section")])
    { Heading = open ?? "Emulators", Back = open == null ? "Settings" : "Emulators", Groups = Sections };
}

// An emulator that its makers offer, as it is shown before the player says yes. Sha256: the checksum they name, null when they name none.
public sealed record EmulatorOffer(string Emulator, string Version, string File, long Size, string Licence, Uri Address, string? Sha256);
