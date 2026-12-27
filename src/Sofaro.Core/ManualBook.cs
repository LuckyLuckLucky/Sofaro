namespace Sofaro.Core;

/// <summary>Where the player is in a manual. Fitted, a page is seen whole, and up and down turn it too. Close up it is as wide as the screen allows, up and
/// down move over it and go on to the next page at its end.</summary>
public sealed class ManualBook(int pages)
{
    public const int Far = 5;
    private const float Step = .3f; // Of the height of the screen.

    public int Pages => pages;
    public int Page { get; private set; }
    public bool Close { get; private set; }
    // How far down on the page, from 0 to 1 of what does not fit.
    public float Down { get; private set; }

    // Tall: the height of the page close up, in heights of the screen. False: there is nothing further.
    public bool Move(int step, float tall)
    {
        if (!Close || tall <= 1) return Turn(step);
        if (step < 0 ? Down > 0 : Down < 1)
        {
            Down = Math.Clamp(Down + step * Step / (tall - 1), 0, 1);
            return true;
        }
        if (!Turn(step)) return false;
        // Reading backwards goes on at the foot of the page before.
        Down = step < 0 ? 1 : 0;
        return true;
    }

    public bool Turn(int step)
    {
        int next = Math.Clamp(Page + step, 0, Math.Max(0, pages - 1));
        if (next == Page) return false;
        (Page, Down) = (next, 0);
        return true;
    }

    public void Zoom() => (Close, Down) = (!Close, 0);
}
