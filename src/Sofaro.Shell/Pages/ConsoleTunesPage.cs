using System.Diagnostics;
using Godot;
using Sofaro.Core;
using Sofaro.Integrations.Models;

namespace Sofaro.Shell;

// Music for each console. Lies over the settings. The console of the row stands beside it, and its music is heard.
internal sealed class ConsoleTunesPage(Desk desk) : IScreen
{
    private ConsoleTunesMenu? menu;
    private Task? opening;
    internal Action Changed = () => { }; // The settings are other ones now.

    public string Trace => $"Settings,{menu!.View.Heading}/{menu.View.Trace}";
    public SettingsView? Rows => menu!.View;
    public (HintKey Key, string Label)[]? Hints => menu!.View.Hints;
    public bool Covers => true;

    private (string? Console, StageItem Item)? subject; // Asked in every picture.
    public StageItem? Subject
    {
        get
        {
            var console = menu!.Heard.Console;
            if (subject is { } known && known.Console == console) return known.Item;
            var item = console == null ? new StageItem(ModelKind.World, "speaker", "", null)
                : desk.List.Worlds.FirstOrDefault(one => !one.HasConsoles && one.Consoles.Contains(console)) is { } world ? new(ModelKind.World, world.Key, console, desk.List.Face(console))
                : new(ModelKind.Console, Consoles.File(console), console, desk.List.Face(console));
            subject = (console, item);
            return item;
        }
    }

    internal void Enter()
    {
        menu = new(desk.Settings, desk.List.Consoles, desk.Sound.Files, desk.Sound.OwnFolder);
        desk.Layer = this;
        desk.Release();
    }

    public void Close() => (menu, subject, desk.Sound.Trial) = (null, null, null);

    public void Tick()
    {
        menu!.Take(desk.Sound.Files);
        desk.Sound.Trial = menu.Heard;
        if (opening is not { IsCompleted: true } done) return;
        opening = null;
        if (done.IsFaulted) GD.PushError($"Music folder: {done.Exception!.InnerException}");
    }

    public bool Input(Commands command, long at)
    {
        if (command.Direction != 0) menu!.Move(command.Direction);
        else if (command.Accept)
        {
            if (menu!.Accept())
            {
                var folder = desk.Sound.Own;
                opening ??= Task.Run(() =>
                {
                    Directory.CreateDirectory(folder);
                    using var opened = Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true });
                });
            }
            else if (menu.Settings != desk.Settings)
            {
                desk.Store.Change(menu.Settings);
                Changed();
            }
        }
        else if (command.Back && !menu!.Back())
        {
            desk.Lift();
            desk.Release();
        }
        return true;
    }
}
