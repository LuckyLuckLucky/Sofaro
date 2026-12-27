using Sofaro.Core;
using Sofaro.Integrations.Recomps;

namespace Sofaro.Shell;

// The options of one game.
internal sealed class OptionsPage(Desk desk, SavesPage saves, NamesPage names, KeyPage keys, ManualPage manual, UpdateWork updates, SmallerWork smaller, ModsPage mods, ManualWork finder, PadKeysPage padKeys) : IScreen
{
    private GameOptions? options;
    private (string Folder, Task<string[]> Programs)? offer;
    private RomNeed? need; // Only for a port that is known to need a file of the original game.
    private Task<(RomAnswer Answer, int Looked, int Away)>? looking;
    private CancellationTokenSource? stop;
    private Task<Dictionary<string, (string Value, string Name)[]>>? pc;
    private Task<string[]>? manuals;
    private Task<GameLook?>? look;
    private Task<bool>? sends; // Whether the controller may send keys to it.
    private (string Folder, string[] Others, Task<(Integrations.Mods.ModScan? Scan, string? Problem)> Look)? modded;

    public string Trace => $"Options,{options!.View.Lines[options.View.Selected].Name}/{options.View.Lines[options.View.Selected].Value}";
    public SettingsView? Rows => options!.View;
    public (HintKey Key, string Label)[]? Hints => options!.View.Hints;
    public bool Covers => true;

    internal void Enter()
    {
        if (desk.List.Count == 0) return;
        Forget();
        need = desk.Games.Needs(desk.List.Current.Id);
        options = new(desk.Games.View.Library, desk.List.Current.Id, Sofaro.Integrations.Local.LocalGames.TitleOf, desk.Games.Edit, desk.Saves == null ? null : saves.Enter, (Says, () => names.Enter(() => { })),
            need == null ? null : (RomTexts.Before(need), Look)) {
                OpenLauncher = address => InstallPage.Open(desk, address), Profile = desk.Games.Profiles.Active, OtherFolder = desk.Games.OtherFolder(desk.List.Current.Id), Family = desk.Games.Profiles.All.Any(one => one.Limited), Age = desk.Games.View.Age(desk.List.Current.Id)
            };
        if (desk.CanPause) options.OfferPause(desk.Settings.PauseGames);
        offer = null;
        var state = desk.Pc;
        pc = Task.Run(() => PcForGame.All.ToDictionary(what => what, state.Choices));
        manuals = desk.Games.Manuals(desk.List.Current.Id);
        var chosen = desk.List.Current.Id;
        look = desk.Games.LookOf(chosen);
        sends = Task.Run(() => desk.Games.MayGetKeys(chosen));
        LookForMods();
        if (options.Gone) { options = null; return; } // Not in the library yet: the first import still runs.
        desk.Show(AppScreen.Options);
    }

    private void SendKeys()
    {
        var id = desk.Games.View.Resolve(desk.List.Current.Id);
        padKeys.Enter(desk.Games.View.Title(id), desk.Games.View.Library.Options.FirstOrDefault(option => option.GameId == id && option.Name == PadSetup.Option)?.Value,
            line => desk.Games.Edit(library => LibraryEdits.Option(library, id, PadSetup.Option, line)));
    }

    private void LeaveMods()
    {
        var id = desk.List.Current.Id;
        if (desk.Games.ModFolderOf(id) is var (folder, others)) modded = (folder, others, Task.Run(() => desk.Games.Mods.LeaveIt(id) ? desk.Games.Mods.Look(id, folder, others) : (null, Say.It("This could not be saved. Try it again."))));
    }

    private void LookForMods()
    {
        var id = desk.List.Current.Id;
        modded = desk.Games.ModFolderOf(id) is var (folder, others) ? (folder, others, Task.Run(() => desk.Games.Mods.Look(id, folder, others))) : null;
    }

    // What the database says about the game, as the player sees it after a correction that is still being saved.
    private (string, string?)? Says(LibrarySnapshot library, string id)
    {
        if (desk.Games.Names?.Finding(id) is not { } finding || NamesList.Of(library, finding) is not { } entry) return null;
        return NamesList.Says(entry, finding, library.Choices.FirstOrDefault(choice => choice.Key == entry.Key), DateOnly.FromDateTime(DateTime.Now));
    }

    // From the question in the details, and back to it.
    internal void EnterNames()
    {
        Enter();
        if (options != null) names.Enter(() => Leave());
    }

    private void Leave()
    {
        desk.Show(AppScreen.Details);
        desk.Files.Ask(desk.List.Current);
    }

    internal void EnterSaves()
    {
        Enter();
        if (options != null) saves.Enter();
    }

    public void Close()
    {
        options = null;
        updates.Leave();
        smaller.Leave();
        finder.Leave();
        Forget();
    }

    // Reads the files of the player beside the screen. It ends with the page.
    private void Look()
    {
        if (need == null || looking != null) return;
        options!.Show(RomTexts.Looking(need));
        stop = new();
        looking = desk.Games.LookForRom(need, stop.Token);
    }

    private void Forget()
    {
        stop?.Cancel();
        (looking, stop, need, manuals, modded, sends, look) = (null, null, null, null, null, null, null);
    }

    internal void Update() => options?.Update(desk.Games.View.Library);

    public bool Input(Commands command, long at)
    {
        if (command.Direction != 0) options!.Move(command.Direction);
        else if (command.Change != 0) options!.Change(command.Change);
        else if (command.Reset) options!.Reset();
        else if (command.Accept)
        {
            options!.Accept();
            // The text is only taken over by Finish.
            if (options.Typed is { } title)
            {
                var (name, longest, help, question) = options.Asks;
                keys.Ask(name, title, longest, help, text => options?.Finish(text), () => { if (options is { Typing: true }) options.Back(); }, question: question);
            }
        }
        else if (command.Back && !options!.Back()) Leave();
        return true;
    }

    public void Tick()
    {
        // The programs are read from the disk, which can sleep. The row appears when they are known.
        if (options!.ProgramFolder is { } from && offer?.Folder != from) offer = (from, GameLibrary.Programs(from));
        if (offer is { Programs.IsCompletedSuccessfully: true } ready && ready.Folder == options.ProgramFolder && options.NeedsPrograms) options.Offer(ready.Programs.Result);
        if (pc is { IsCompleted: true } known)
        {
            pc = null;
            if (known.IsCompletedSuccessfully) options.OfferPc(known.Result);
        }
        if (look is { IsCompleted: true } old && !options.Typing)
        {
            look = null;
            options.OfferLook(old.IsCompletedSuccessfully ? old.Result : null);
        }
        if (sends is { IsCompleted: true } may && !options.Typing)
        {
            sends = null;
            if (may.IsCompletedSuccessfully && may.Result) options.OfferKeys(SendKeys);
        }
        // Not while the title is typed: the rows would move under it.
        if (!options.Typing)
        {
            var game = desk.List.Current.Id;
            var update = updates.Of(game);
            options.OfferUpdate(update, () => updates.Refuse(game, update!));
            options.OfferSmaller(smaller.Of(game), () => smaller.Press(game));
            var come = finder.Tick();
            var search = finder.Of(game);
            options.OfferManualSearch(search?.Row, search?.Less == true, search?.More == true, finder.Press, finder.Turn);
            if (come != null)
            {
                manuals = desk.Games.Manuals(game);
                manual.Enter(come); // "Load and read".
                return;
            }
        }
        if (modded is { Look.IsCompleted: true } ended)
        {
            modded = null;
            if (ended.Look.IsCompletedSuccessfully)
            {
                var (scan, problem) = ended.Look.Result;
                // A folder that cannot be read says nothing about mods, unless there were some a moment ago.
                if (scan == null ? options.HasMods || desk.Games.Mods.Unfinished(desk.List.Current.Id) : scan.Mods.Length > 0)
                    options.OfferMods(scan?.Mods.Length ?? 0, scan?.Mods.Count(mod => mod.On) ?? 0, scan == null ? problem : null,
                        () => { if (scan == null) LookForMods(); else mods.Enter(desk.List.Current.Id, ended.Folder, ended.Others, scan, () => { if (options != null) LookForMods(); }); }, LeaveMods);
            }
        }
        if (manuals is { IsCompleted: true } found)
        {
            manuals = null;
            if (found.IsCompletedSuccessfully && found.Result.Length > 0) options.OfferManuals(found.Result, manual.Enter);
        }
        if (looking is { IsCompleted: true } done)
        {
            looking = null;
            options.Show(done.IsCompletedSuccessfully ? RomTexts.After(need!, done.Result.Answer, done.Result.Looked, done.Result.Away) : RomTexts.Before(need!));
        }
        if (options.Gone) desk.CloseMenu();
    }
}
