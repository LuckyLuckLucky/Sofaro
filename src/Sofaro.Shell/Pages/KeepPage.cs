using Sofaro.Core;

namespace Sofaro.Shell;

// "Keep this picture?" after a change of the renderer. It lies over home, which stays visible: that is the picture in question.
internal sealed class KeepPage(Desk desk, QuickScreen paint) : IScreen
{
    private KeepPicture? question;
    private bool pressed;

    public string Trace => $"Keep,{question!.View.Trace}";
    public (HintKey Key, string Label)[]? Hints => question!.View.Hints;
    public bool Covers => true;

    // Every frame. The time goes on whatever the player does, also while another window is in front. Only a game stops it.
    internal void Work()
    {
        if (!desk.Renderer.Asks) return;
        // A game that was found again has the screen first.
        bool shown = desk.Flow.State == LaunchState.Browsing;
        if (question == null && !shown) return;
        if (question == null)
        {
            question = desk.Renderer.Question(desk.Settings.Renderer);
            desk.CloseMenu();
        }
        if (shown && desk.Layer != this) desk.Lift();
        if (shown) desk.Layer = this;
        else if (desk.Layer == this) desk.Lift();
        question.Tick(System.Environment.TickCount64, shown);
        if (question.Answer is { } keep)
        {
            desk.Renderer.Answer(keep, pressed, desk.Store);
            desk.Lift();
            desk.Release();
            paint.Show(null, () => null);
        }
        else paint.Show(shown ? question.View : null, () => null);
    }

    public bool Input(Commands command, long at)
    {
        if (command.Direction != 0) question!.Move(command.Direction);
        else if (command.Accept || command.Back)
        {
            pressed = true;
            if (command.Accept) question!.Accept();
            else question!.Back();
        }
        return true;
    }
}
