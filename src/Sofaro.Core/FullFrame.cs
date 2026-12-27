namespace Sofaro.Core;

public readonly record struct FrameBox(int Left, int Top, int Right, int Bottom)
{
    public int Width => Right - Left;
    public int Height => Bottom - Top;
}

/// <summary>A window that draws with OpenGL and is exactly as large as its screen is real fullscreen for the graphics driver. When the screen runs below its largest
/// size, the driver puts it to that size a second later (Intel Arc, 1080p on a 4K screen, measured on 2026-12-27: 3 of 3 starts of mGBA). The game is a quarter in the corner then, and
/// so is everything of Sofaro. Two points more in its height, and the screen stays as it is (3 of 3). Afterwards that helps no more: then only the window is made large
/// again, once for each start and once each time the game comes back from the menu.</summary>
public sealed class FullFrame
{
    public const int WatchMs = 15_000, SteadyMs = 500;
    private long? until, since;
    private int done; // How often its window was made to hang over the screen.
    private bool watched, behind, draws, hangs; // Draws: with OpenGL.
    // Watched: this game is one of those. Behind: Sofaro lies over it. Hangs: its window may need two points more.

    // A game has started. Emulated: only those are watched, a PC game may have any window it likes.
    public void Started(long now, bool emulated, bool openGl = false)
    {
        (until, since, watched, behind, hangs) = (emulated ? now + WatchMs : null, null, emulated, false, openGl);
        (draws, done) = (openGl, 0);
    }
    public void Stop() => (until, since, watched, behind, hangs) = (null, null, false, false, false);
    // Once per frame while it runs. Front: the game is in front, not Sofaro.
    public void Seen(long now, bool front)
    {
        if (watched && front && behind) (until, since, hangs, done) = (now + WatchMs, null, draws, 0);
        behind = !front;
    }

    public bool Watches => until != null;

    // True: its window has to hang over the screen by two points now, and not later. Grows: whether the screen can be larger than it is, asked once. An emulator can put its window
    // back while it still loads its game (mGBA does), so this is done a few times and not for ever.
    public const int MostHangs = 6;
    public bool Hangs(FrameBox? window, FrameBox screen, Func<bool> grows)
    {
        if (!hangs || until == null || window is not { Width: > 0 } box || box != screen) return false;
        hangs = done == 0 ? grows() : done < MostHangs;
        if (hangs) done++;
        return hangs;
    }

    // Once per frame while the game is in front. Window is null for one with a frame or a title: that size is wanted. True: make it as large as the screen.
    public bool Tick(long now, FrameBox? window, FrameBox screen)
    {
        if (until == null) return false;
        if (now >= until)
        {
            until = null;
            return false;
        }
        // In the corner and clearly smaller on both sides. A few points less are a choice, and so is a bar at one side.
        if (window is not { Width: > 0, Height: > 0 } box || (box.Left, box.Top) != (screen.Left, screen.Top) || box.Width * 4 > screen.Width * 3 || box.Height * 4 > screen.Height * 3)
        {
            since = null;
            return false;
        }
        since ??= now;
        if (now - since < SteadyMs) return false;
        until = null;
        return true;
    }
}
