using System.Globalization;

namespace Sofaro.Core;

// What can be done with the files of a game. Format: "CHD". Size: what they need now. Folder: where they lie. Problem: why not.
public sealed record SmallerOffer(string Format, long Size, string Folder, string? Problem = null);

/// <summary>The row "Convert it" in the options of a game: what is offered, the second press, how far it is and what came of it. One game at a time, and it goes
/// on while the player does something else.</summary>
public sealed class SmallerRow
{
    private string? asked; // The game for which the next press means yes.
    private (string Game, string Text, bool Good)? ended;

    // The game whose files are being stored smaller right now, and what is done with them.
    public string? Working { get; private set; }
    private string doing = "";

    // Another game, or another row, or the page was left.
    public void Leave() => asked = null;

    // True: the player has said yes, and it begins.
    public bool Press(string game, SmallerOffer? offer)
    {
        if (Working != null || offer is not { Problem: null }) return false;
        ended = null;
        if (asked != game)
        {
            asked = game;
            return false;
        }
        (asked, Working, doing, stopping) = (null, game, Say.It("Begins…"), false);
        return true;
    }

    // By itself: the player has allowed it for all games. False: another one is being converted.
    public bool Begin(string game)
    {
        if (Working != null) return false;
        (ended, Working, doing, stopping) = (null, game, Say.It("Begins…"), false);
        return true;
    }

    // True: it is this game, and the player wants it to end.
    public bool Stop(string game)
    {
        if (Working != game || stopping) return false;
        return stopping = true;
    }
    private bool stopping;

    public void Doing(string text) => doing = text;

    // Problem: the game is as it was. After: what its files need now.
    public void End(string? problem, long before = 0, long after = 0, string originals = "")
    {
        if (Working is not { } game) return;
        ended = (game, problem ?? (originals == "" ? Say.It($"{Size(before)} have become {Size(after)}. It is the same game, byte for byte, and the old files are deleted.") : Say.It($"{Size(before)} have become {Size(after)}. The old files could not be deleted yet and lie in {originals}.")), problem == null);
        Working = null;
    }

    // Null: there is nothing to say about this game.
    public OwnRow? Of(string game, SmallerOffer? offer)
    {
        var name = Say.It("Convert to a smaller format");
        if (Working == game) return new(name, stopping ? Say.It("Stops…") : doing, Say.It("You can go on and look at other games. When you start one, this stops and nothing is changed."), stopping ? null : Say.It("Stop"));
        if (ended is { } last && last.Game == game) return new(name, last.Good ? Say.It("Done") : Say.It("Not done"), last.Text, last.Good || offer is not { Problem: null } ? null : Say.It("Try again"));
        if (offer == null) return null;
        if (offer.Problem != null) return new(name, Say.It("Not possible"), offer.Problem, null);
        if (Working != null) return new(name, Size(offer.Size), Say.It("Another game is being converted. One at a time."), null);
        return asked == game ? new(name, Say.It("Press again to do it"), Say.It($"The new file is made and compared byte for byte first, which can take many minutes. Then the old files in {offer.Folder} are deleted. Hours, saves and cover stay with the game."), Say.It("Yes, do it"))
            : new(name, Size(offer.Size), Say.It($"To {offer.Format}. Nothing of the game is changed or left out, only its file needs less room. How much differs from game to game."), Say.It("Convert it"));
    }

    private static string Size(long bytes) => bytes < 1L << 30 ? Say.It($"{Math.Max(1, bytes >> 20)} MB") : Say.It($"{(bytes / (double)(1L << 30)).ToString("0.0", CultureInfo.InvariantCulture)} GB");
}
