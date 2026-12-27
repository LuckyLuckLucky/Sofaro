namespace Sofaro.Core;

/// <summary>For some seconds after a game Sofaro stays in front, when Steam puts itself there by its own will. Over Steam Link it does that right after
/// Sofaro has come back. Never a fight: twice at most, and not at all once somebody has pressed something.</summary>
public sealed class FrontKeeper
{
    public const int KeepMs = 8_000, Most = 2, SettleMs = 300;
    private static readonly string[] Pushy = ["steam", "steamwebhelper"];

    private long? until, seen;
    private int tries;
    private string? told;

    // What to write into the log, once for each program that came to the front. Null most of the time.
    public string? Note { get; private set; }
    public bool Watches => until != null;

    // Sofaro is in front again after a game.
    public void Returned(long now) => (until, seen, tries, told, Note) = (now + KeepMs, null, 0, null, null);

    // The next start, or the player goes somewhere else.
    public void Stop() => (until, seen, Note) = (null, null, null);

    // Once per frame while it watches. Front: the program that is in front, null for Sofaro itself, empty for one that nobody can name. Pressed:
    // somebody has touched a button, a key or the mouse since the last call. True: Sofaro comes to the front now.
    public bool Tick(long now, string? front, bool pressed)
    {
        Note = null;
        if (until == null) return false;
        if (now >= until || pressed)
        {
            Stop();
            return false;
        }
        if (front == null)
        {
            seen = null;
            return false;
        }
        if (told != front) Note = $"After the game {(front == "" ? "an unknown program" : front + ".exe")} is in front"; // With its ending, or a report would not take the name out.
        told = front;
        if (!Pushy.Contains(front, StringComparer.OrdinalIgnoreCase) || tries >= Most) return false;
        // Its window is often followed by a second one.
        seen ??= now;
        if (now - seen < SettleMs) return false;
        seen = null;
        tries++;
        return true;
    }
}
