using Sofaro.Core;

namespace Sofaro.Shell;

// "Install a game" lies over the settings. The launcher does the work, and the search for new games notices what it brings.
internal sealed class InstallPage(Desk desk) : IScreen
{
    private InstallMenu? menu;
    private Task<(bool Key, InstallOffer[] Owned)>? asking;
    private (bool Key, InstallOffer[] Owned)? known;
    private LibrarySnapshot? shown;
    private CancellationTokenSource stop = new();

    // The title of a game is none of the business of a trace.
    public string Trace => $"Settings,{menu!.View.Heading}/{menu.View.Selected + 1} of {menu.View.Lines.Length}";
    public SettingsView? Rows => menu!.View;
    public (HintKey Key, string Label)[]? Hints => menu!.View.Hints;
    public bool Covers => true;
    public StageItem? Subject => new(Sofaro.Integrations.Models.ModelKind.World, "pc", "", null);

    internal void Enter()
    {
        stop = new();
        menu = new(desk.Settings);
        (known, shown) = (null, null);
        asking = desk.Games.Owned(desk.Settings.LookUpGames, stop.Token);
        desk.Layer = this;
        desk.Release();
    }

    public void Close()
    {
        stop.Cancel();
        (menu, asking) = (null, null);
    }

    public void Tick()
    {
        bool news = false;
        if (asking is { IsCompleted: true } done)
        {
            asking = null;
            known = done.IsCompletedSuccessfully ? done.Result : (false, []);
            news = true;
        }
        var library = desk.Games.View.Library;
        if (!news && ReferenceEquals(library, shown)) return;
        shown = library;
        // What is installed is not offered, also when its launcher is hidden.
        var here = desk.Games.View.All.Installations.Where(place => place.Source == LibrarySources.Steam && place.State != InstallState.Missing).Select(place => place.SourceKey).ToHashSet(StringComparer.Ordinal);
        var before = InstallMenu.Before(library);
        here.UnionWith(before.Where(one => one.Source == LibrarySources.Steam).Select(one => one.Key)); // They stand there already.
        menu!.Take(before, known?.Owned, here, known?.Key ?? true);
    }

    public bool Input(Commands command, long at)
    {
        if (command.Direction != 0) menu!.Move(command.Direction);
        else if (command.Page != 0) menu!.Section(command.Page);
        else if (command.Accept)
        {
            if (menu!.Accept() is { } game && !Open(desk, StoreLinks.Install(game.Source, game.Key))) menu.Fail();
        }
        else if (command.Back)
        {
            desk.Lift();
            desk.Release();
        }
        return true;
    }

    // Only the addresses of StoreLinks. A test run opens nothing.
    internal static bool Open(Desk desk, string? address)
    {
        if (address == null) return false;
        if (desk.Probe) return true;
        try
        {
            using var opened = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(address) { UseShellExecute = true });
            return true;
        }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or IOException or InvalidOperationException) { return false; }
    }
}
