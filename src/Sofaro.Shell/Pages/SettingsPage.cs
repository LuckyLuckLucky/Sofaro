using Sofaro.Core;

namespace Sofaro.Shell;

internal sealed class SettingsPage : IScreen
{
    private readonly Desk desk;
    private readonly SettingsScreen paint;
    private readonly GameTrailers trailers;
    private readonly ImportPage import;
    private readonly NamesPage names;
    private readonly PadPage pads;
    private readonly WelcomePage welcome;
    private readonly EmulatorPage emulators;
    private readonly TwinsPage twins;
    private readonly PcPage pc;
    private readonly PhonePage phone;
    private readonly QuestionsPage questions;
    private readonly NewsPage news;
    private readonly CopiesPage copies;
    private readonly InstallPage install;
    private readonly FoldersPage folders;
    private readonly ProfilesPage profiles;
    private readonly TransferPage transfer;
    private readonly ReportPage report;
    private readonly KeysPage keys;
    private readonly ConsoleTunesPage tunes;
    private Task<string>? keyCount;
    private string keyRow = "";
    private SettingsMenu? menu;
    private Task<bool>? achievementKey; // Asked each time the settings open.

    internal SettingsPage(Desk desk, SettingsScreen paint, GameTrailers trailers, ImportPage import, NamesPage names, PadPage pads, WelcomePage welcome, KeyPage typing, NewsPage news)
    {
        (this.desk, this.paint, this.trailers, this.import, this.names, this.pads, this.welcome) = (desk, paint, trailers, import, names, pads, welcome);
        phone = new(desk);
        (emulators, twins, pc, transfer) = (new(desk), new(desk), new(desk), new(desk) { Taken = () => menu?.Take(desk.Settings) });
        report = new(desk, Version);
        questions = new(desk);
        this.news = news;
        copies = new(desk);
        tunes = new(desk) { Changed = () => menu?.Take(desk.Settings) };
        install = new(desk);
        folders = new(desk) { Changed = () => menu?.Take(desk.Settings) };
        welcome.Folders = folders;
        profiles = new(desk, typing, () => desk.Flow.Profile = desk.Games.Profiles.Active.Id is { Length: > 0 } id ? id : null);
        keys = new(desk, typing) { Changed = () => { desk.Games.KeysChanged(); AskForKeys(); } };
        welcome.Changed = () => menu?.Take(desk.Settings);
        welcome.After = (import, players) =>
        {
            if (import) next.Enqueue(ToImport);
            if (players != PlayersHere.One) next.Enqueue(profiles.Enter);
            setup = !welcome.Again;
        };
        import.Taken = () => menu?.Take(desk.Settings);
    }

    public string Trace => $"Settings,{menu!.View.Trace}";
    public SettingsView? Rows => menu!.View;
    public (HintKey Key, string Label)[]? Hints => menu!.View.Hints;
    public bool Covers => true;
    public StageItem? Subject => menu!.Open switch
    {
        "Display" when menu.View.Preview == SettingsPreview.Intro => IntroPreview.Room,
        "Display" => new(Sofaro.Integrations.Models.ModelKind.World, "apps", "", null),
        "Sound" => new(Sofaro.Integrations.Models.ModelKind.World, "speaker", "", null),
        "Controller" => new(Sofaro.Integrations.Models.ModelKind.World, "controller", "", null),
        "About" => new(Sofaro.Integrations.Models.ModelKind.World, "pc", "", null),
        _ => null
    };

    // The build adds the commit after a plus sign.
    private static string Version()
    {
        var version = System.Reflection.CustomAttributeExtensions.GetCustomAttribute<System.Reflection.AssemblyInformationalVersionAttribute>(
            typeof(Main).Assembly)?.InformationalVersion.Split('+') ?? ["unknown"];
        return version.Length > 1 ? $"{version[0]} ({version[1][..Math.Min(7, version[1].Length)]})" : version[0];
    }

    public void Open()
    {
        desk.Renderer.Note = null; // From here on the row tells it.
        menu = new(desk.Settings, new(Version(),
            $"{Godot.RenderingServer.GetCurrentRenderingDriverName()} ({Godot.RenderingServer.GetCurrentRenderingMethod()})", desk.Folder), renderer: OperatingSystem.IsWindows() ? desk.Renderer.Row() : null, limited: desk.Games.Profiles.Active.Limited)
        {
            Search = desk.Games.Search,
            ShowAgain = id => desk.Games.Edit(library => LibraryEdits.Hide(library, id, hidden: false)),
            Import = import.Enter,
            Names = names.Enter,
            Twins = twins.Enter,
            Questions = questions.Enter,
            Emulators = emulators.Enter,
            OwnKeys = keys.Enter,
            Copies = copies.Enter,
            Install = install.Enter,
            Folders = () => folders.Enter(),
            Profiles = profiles.Enter,
            TestPads = pads.Enter,
            ConsoleTunes = tunes.Enter,
            WatchIntro = () => desk.WatchIntro(),
            FirstPages = welcome.Enter,
            News = news.Enter,
            Transfer = transfer.Enter,
            Report = report.Enter,
            ThisPc = OperatingSystem.IsWindows() ? pc.Enter : null, Phone = phone.Enter,
            DeleteTrailers = () =>
            {
                desk.Games.Keep?.DeleteAll();
                // Or all of them would be loaded again at once.
                if (menu!.Settings.Trailers == TrailerMode.Files) menu.Take(menu.Settings with { Trailers = TrailerMode.Stream });
            }
        };
        AskForKeys();
        import.ReadLibrary();
    }

    private void AskForKeys()
    {
        achievementKey = desk.Games.HasAchievementKey();
        var games = desk.Games;
        keyCount = Task.Run(() => KeysMenu.Count(KeysMenu.All.Select(one => one.Secret).Where(name => games.Secrets.Read(name) != null).ToHashSet()));
    }

    public void Close()
    {
        menu = null;
        // A profile that was chosen leads out of the settings by itself. The next time they simply open.
        setup = false;
        next.Clear();
    }

    internal void ToProfiles() => profiles.Enter();

    internal void ToImport()
    {
        menu!.ToLibrary();
        import.Enter();
    }

    public bool Input(Commands command, long at)
    {
        if (command.Direction != 0)
        {
            if (menu!.View.Licences) paint.Scroll(3 * command.Direction);
            else menu.Move(command.Direction);
        }
        else if (command.Change != 0) menu!.Change(command.Change);
        else if (command.Page != 0) menu!.Section(command.Page);
        else if (command.Reset) menu!.Reset();
        else if (command.Accept) menu!.Accept();
        else if (command.Back && !menu!.Back())
        {
            desk.CloseMenu();
            return true;
        }
        if (menu!.Settings == desk.Settings) return true;
        desk.Store.Change(menu.Settings);
        Look.Use(desk.Settings);
        return true;
    }

    // What opens after the setup, one after the other. The last one leads to the games.
    private readonly Queue<Action> next = [];
    private bool setup;

    public void Tick()
    {
        if (desk.Layer == null && next.TryDequeue(out var open)) open();
        else if (desk.Layer == null && setup)
        {
            setup = false;
            desk.CloseMenu();
            return;
        }
        import.Poll();
        if (keyCount is { IsCompletedSuccessfully: true } count) (keyRow, keyCount) = (count.Result, null);
        menu!.Use(desk.Hints.Current);
        menu!.Update(desk.Games.Info with { Folders = desk.Games.Searches, Music = desk.Sound.Help, Import = import.Row(), Names = desk.Games.Names?.Row, Twins = !desk.Games.Saves ? null : desk.Games.Twins is { Length: > 0 and var many } ? $"{many} to check" : desk.Games.AcrossConsoles is { Length: > 0 and var more } ? Say.It($"{more} on several consoles") : null, Questions = desk.Games.Saves && desk.Games.Questions is { Length: > 0 and var asked } ? Say.It($"{asked} to look at") : null, Emulators = desk.Games.HasEmulated, Keys = keyRow, Copies = copies.Row, Install = desk.Games.HasLauncher, Profile = ProfilesMenu.Name(desk.Games.Profiles.Active), ImportProblem = desk.Games.CoverProblem, Kept = desk.Games.Keep?.Kept, KeptProblem = desk.Games.Keep?.Problem, NoYouTube = trailers.NoWeb, NoAchievementKey = achievementKey is { IsCompletedSuccessfully: true, Result: false } });
    }
}
