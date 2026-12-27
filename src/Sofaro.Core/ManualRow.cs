namespace Sofaro.Core;

// One manual on the internet. From: who has it. Language: two letters, null when nobody says it. Sha1: what its file must have, when its place says so.
public sealed record ManualOffer(string Title, string From, Uri Address, long Size, string? Language = null, string? Sha1 = null);

public enum ManualOrder { None, Look, Load }

/// <summary>The row "Manual from the internet" in the options of a game: nothing is asked before the first press, and nothing is loaded before the player has seen
/// what it is. Left and right show the other finds.</summary>
public sealed class ManualRow
{
    private enum Stage { Rest, Looking, Offers, Loading, Said }
    private Stage stage;
    private ManualOffer[] offers = [];
    private int at, percent;
    private string said = "";

    public ManualOffer? Chosen => stage is Stage.Offers or Stage.Loading ? offers[at] : null;
    public bool Less => stage == Stage.Offers && at > 0;
    public bool More => stage == Stage.Offers && at < offers.Length - 1;

    // Another game, or the page was left.
    public void Leave() => (stage, offers, at, percent, said) = (Stage.Rest, [], 0, 0, "");

    public ManualOrder Press()
    {
        if (stage is Stage.Looking or Stage.Loading) return ManualOrder.None;
        (stage, var order, percent) = stage == Stage.Offers ? (Stage.Loading, ManualOrder.Load, 0) : (Stage.Looking, ManualOrder.Look, 0);
        return order;
    }

    public void Turn(int step)
    {
        if (stage == Stage.Offers) at = Math.Clamp(at + step, 0, offers.Length - 1);
    }

    // Problem: nobody could be asked.
    public void Found(ManualOffer[] all, string? problem = null)
    {
        if (stage != Stage.Looking) return;
        if (all.Length > 0) (stage, offers, at) = (Stage.Offers, all, 0);
        else (stage, said) = (Stage.Said, problem ?? Say.It("Neither Steam nor the Internet Archive has one that surely belongs to this game."));
    }

    // From 0 to 1.
    public void Loading(double part) => percent = (int)(Math.Clamp(part, 0, 1) * 100);

    // Null: it is there, and the row is as new.
    public void Loaded(string? problem)
    {
        if (stage != Stage.Loading) return;
        if (problem == null) Leave();
        else (stage, said) = (Stage.Said, problem);
    }

    public OwnRow Row
    {
        get
        {
            var name = Say.It("Manual from the internet");
            return stage switch
            {
                Stage.Looking => new(name, Say.It("Looking…"), Say.It("Steam and the Internet Archive are asked for this game."), null),
                Stage.Loading => new(name, $"{percent} %", offers[at].Title, null),
                Stage.Said => new(name, Say.It("Not there"), said, Say.It("Look again")),
                Stage.Offers => new(name, offers.Length == 1 ? Size(offers[at].Size) : $"{at + 1} / {offers.Length}",
                    $"{offers[at].Title}. {(offers[at].Language is { } language ? Say.It($"Language: {language.ToUpperInvariant()}") : Say.It("Nobody says its language"))}, {Size(offers[at].Size)}, {offers[at].From}.", Say.It("Load and read")),
                _ => new(name, "", Say.It("Looks at Steam and in the Internet Archive, where people have scanned the manuals of old games. You see what was found before anything is loaded."), Say.It("Look for one"))
            };
        }
    }

    private static string Size(long bytes) => bytes < 1 << 20 ? "1 MB" : $"{(bytes + (1 << 19)) >> 20} MB";
}
