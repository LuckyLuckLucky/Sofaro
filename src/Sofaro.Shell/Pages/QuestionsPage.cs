using Sofaro.Core;

namespace Sofaro.Shell;

// "Games with a question" lies over the settings and leads to the options of a game.
internal sealed class QuestionsPage(Desk desk) : IScreen
{
    private const int SettleMs = 600;
    private QuestionsMenu? menu;
    private long moved; // Since when another game is selected. A press that was meant for the one before does nothing.

    public string Trace => $"Settings,{menu!.View.Heading}/{menu.View.Trace}";
    public SettingsView? Rows => menu!.View;
    public (HintKey Key, string Label)[]? Hints => menu!.View.Hints;
    public bool Covers => true;
    public bool Wide => true;

    internal void Enter()
    {
        menu = new(desk.Settings, desk.Games.Questions ?? [], Open, question => desk.Games.Edit(library => LibraryQuestions.Fine(library, question)));
        desk.Layer = this;
        desk.Release();
    }

    // The game can be hidden by a search or another console, so the list is whole first.
    private void Open(GameQuestion question)
    {
        desk.List.Search("");
        desk.List.Filter(null, null);
        if (!desk.List.Return(new("", "", "", question.GameId, 0)))
        {
            desk.Felt(Feel.Refused);
            return;
        }
        desk.Displayed = null;
        desk.OpenOptions();
    }

    public void Close() => menu = null;

    public void Tick()
    {
        if (desk.Games.Questions is { } now && menu!.Update(now)) moved = System.Environment.TickCount64;
    }

    public bool Input(Commands command, long at)
    {
        if (command.Direction != 0) menu!.Move(command.Direction);
        else if ((command.Accept || command.Reset) && System.Environment.TickCount64 - moved < SettleMs) return true;
        else if (command.Accept) menu!.Accept();
        else if (command.Reset) menu!.Fine();
        else if (command.Back)
        {
            desk.Lift();
            desk.Release();
        }
        return true;
    }
}
