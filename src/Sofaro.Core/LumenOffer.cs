namespace Sofaro.Core;

// There: whether Playnite has a library on this PC, null while nobody knows yet. Wanted: the player has not said "Not now".
// Importing: the import is open or runs. Here: the player sees Sofaro and not a game.
public readonly record struct OfferInput(bool? There, bool Imported, bool Wanted, bool Saves, bool Searching, int Games, bool Importing, bool Here);

// Whether home offers the import from Lumen, and whether the internet may look for covers and facts. Playnite has most of
// them already, so the internet waits for the answer. But not for ever: a player who never answers gets them too.
public sealed class LumenOffer
{
    public const long PatienceMs = 10 * 60 * 1000;
    private const long LongestFrame = 1000; // A sleep of the PC is no waiting.
    private long? last;
    private long waited;

    public bool Open { get; private set; }
    public bool InternetMayBegin { get; private set; }

    // Once per frame, with one steady clock.
    public void Tick(long now, OfferInput input)
    {
        Open = input is { There: true, Imported: false, Wanted: true, Saves: true, Searching: false, Games: > 0 };
        if (Open && input is { Here: true, Importing: false } && last is { } before) waited += Math.Clamp(now - before, 0, LongestFrame);
        last = now;
        InternetMayBegin = !input.Importing && (input.Imported || !input.Wanted || input.There == false || waited >= PatienceMs);
    }
}
