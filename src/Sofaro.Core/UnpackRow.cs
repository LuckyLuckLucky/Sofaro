using System.Globalization;

namespace Sofaro.Core;

// A game in an archive that its emulator cannot open. Size: what comes out of it. Problem: why it cannot be unpacked.
// Olds: folders with what was unpacked from earlier archives of this name. Waits: it has to be unpacked. Otherwise there is only something to say about those folders.
public sealed record UnpackOffer(string Emulator, long Size, string Folder, string? Problem = null, string Olds = "", bool Waits = true);

/// <summary>The row "Unpack" in the options of such a game: what is offered, the second press, how far it is and what came of it. One game at a time, and it goes on while the player
/// looks at other games.</summary>
public sealed class UnpackRow
{
    private string? asked; // The game for which the next press means yes.
    private (string Game, string? Problem, string? Old)? ended;
    private string doing = "";
    private bool stopping;

    public string? Working { get; private set; }

    /// <summary>For the page of the game: "Unpack the game first" would be wrong there now.</summary>
    public StartProblem? Now(string game) => Working == game ? new($"{(doing.EndsWith('…') ? doing : doing + ".")} {Say.It("The game can start when that is done.")}") : null;

    public void Leave() => asked = null;

    // True: the player has said yes, and it begins.
    public bool Press(string game, UnpackOffer? offer)
    {
        if (Working != null || offer is not { Problem: null, Waits: true }) return false;
        ended = null;
        if (asked != game)
        {
            asked = game;
            return false;
        }
        (asked, Working, doing, stopping) = (null, game, Say.It("Begins…"), false);
        return true;
    }

    // True: it is this game, and the player wants it to end.
    public bool Stop(string game) => Working == game && !stopping && (stopping = true);

    public void Doing(double part) => doing = Say.It($"Unpacking, {part:P0}");

    // Problem: everything is as it was. Old: where the files of an earlier archive of this name lie now.
    public void End(string? problem, string? old = null)
    {
        if (Working is { } game) ended = (game, problem, old);
        Working = null;
    }

    // Null: there is nothing to say about this game.
    public OwnRow? Of(string game, UnpackOffer? offer)
    {
        var name = Say.It("Unpack the game");
        if (Working == game) return new(name, stopping ? Say.It("Stops…") : doing, Say.It("You can go on and look at other games. When you start one, this stops and nothing is changed."), stopping ? null : Say.It("Stop"));
        // Offered again: the unpacked folder is gone, so it is not done any more.
        if (ended is { Problem: null } done && done.Game == game && offer is not { Waits: true }) return new(name, Say.It("Done"), Say.It("The game can start now. The archive was not touched.") + (done.Old == null ? "" : " " + Say.It($"What was unpacked before lies in {done.Old}. Your saves can be among it.")), null);
        if (ended is { Problem: { } why } last && last.Game == game) return new(name, Say.It("Not done"), why, offer is { Problem: null } ? Say.It("Try again") : null);
        if (offer == null) return null;
        if (!offer.Waits) return offer.Olds == "" ? null : new(name, Say.It("Done"), Before(offer), null);
        if (offer.Problem != null) return new(name, Say.It("Not possible"), offer.Problem, null);
        if (Working != null) return new(name, Size(offer.Size), Say.It("Another game is being unpacked. One at a time."), null);
        return asked == game ? new(name, Say.It("Press again to do it"), Say.It($"{Size(offer.Size)} go into {offer.Folder}. The archive stays where it is and is needed further on. To take it back, delete that folder."), Say.It("Yes, do it"))
            : new(name, Size(offer.Size), Say.It($"{offer.Emulator} cannot open this archive. Sofaro can unpack it beside it, and the game starts from there. Hours, saves and cover stay with the game.") + (offer.Olds == "" ? "" : " " + Before(offer)), Say.It("Unpack it"));
    }

    private static string Before(UnpackOffer offer) => Say.It($"What was unpacked before lies in {offer.Olds}. Your saves can be among it.");

    private static string Size(long bytes) => bytes < 1L << 30 ? Say.It($"{Math.Max(1, bytes >> 20)} MB") : Say.It($"{(bytes / (double)(1L << 30)).ToString("0.0", CultureInfo.InvariantCulture)} GB");
}
