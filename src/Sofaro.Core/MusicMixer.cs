namespace Sofaro.Core;

/// <summary>Two players for music. The mixer says what they do, the shell does it. Deck is 0 or 1.</summary>
public interface IMusicDecks
{
    // Beside the screen. The answer comes back through MusicMixer.Loaded or Broken.
    void Load(string folder, string file, double at);
    void Play(int deck, double at);
    void Pause(int deck, bool paused);
    void Stop(int deck);
    bool Playing(int deck); // False when the piece has come to its end. Not asked while it rests.
    double At(int deck);
    void Level(int deck, float level); // 0 to 1, even steps for the ear.
}

/// <summary>Which piece is heard, how one goes while the next one comes, and where each goes on. Knows no sound, so every way through it
/// can be tested.</summary>
public sealed class MusicMixer(MusicPlan plan, IMusicDecks decks)
{
    public const double Settle = .4; // So long a console must stay chosen before its music comes.
    public const double Rise = 1, Fall = .25; // Seconds.
    private const double Whole = 1; // A piece that ends sooner than this, from its beginning, is none.

    private sealed class Deck
    {
        internal string? Folder, File;
        internal float Level;
        internal double Heard; // Since it began, without the time it rested.
        internal bool Rests, FromStart;
    }

    private readonly Deck[] all = [new(), new()];
    private int now; // The deck that is heard.
    private string? wanted, asked;
    private double steady;
    private bool loading;

    public string? Wanted => wanted;
    public string? File => all[now].File;

    // Once per frame. Quiet: a game, a trailer, or another window in front. Place: the folder for the chosen console, null for none.
    public void Tick(double delta, bool on, bool quiet, string? place)
    {
        if (!on) (wanted, asked) = (null, null);
        else if (!quiet)
        {
            if (place != asked) (asked, steady) = (place, 0);
            else if (place != wanted && (steady += delta) >= Settle) Go(place);
            var deck = all[now];
            if (deck.File != null && !deck.Rests && !decks.Playing(now)) Ended(deck);
            if (deck.File == null) Next();
        }

        for (int i = 0; i < all.Length; i++)
        {
            var deck = all[i];
            if (deck.File == null) continue;
            bool heard = i == now && on && !quiet && deck.Folder == wanted;
            deck.Level = (float)Math.Clamp(deck.Level + (heard ? delta / Rise : -delta / (quiet ? Fall : Rise)), 0, 1);
            decks.Level(i, deck.Level);
            if (heard)
            {
                deck.Heard += delta;
                Rest(i, false);
            }
            // During a game it only rests. Another console or "Off" ends it, and later it goes on from here.
            else if (deck.Level <= 0)
            {
                if (i == now && on && deck.Folder == wanted) Rest(i, true);
                else End(i);
            }
        }
    }

    private void Rest(int i, bool rests)
    {
        if (all[i].Rests == rests) return;
        all[i].Rests = rests;
        decks.Pause(i, rests);
    }

    private void Go(string? place)
    {
        wanted = place;
        // It may still be fading out, on this deck or on the other one. Then it only comes back.
        if (place == null || all[now].Folder == place) return;
        if (all[1 - now].Folder == place || all[now].File != null) now = 1 - now;
    }

    private void Ended(Deck deck)
    {
        // It can be loaded and even has a length, but there is nothing to hear. Alone in its folder it would be loaded without end.
        if (deck.FromStart && deck.Heard < Whole) plan.Failed(deck.File!);
        Clear(deck);
    }

    private void Clear(Deck deck)
    {
        int i = Array.IndexOf(all, deck);
        // Stopping at a pause leaks in Godot 4.8 (issue 125785).
        Rest(i, false);
        (deck.Folder, deck.File) = (null, null);
        decks.Stop(i);
    }

    private void End(int i)
    {
        plan.Rest(all[i].Folder!, all[i].File!, decks.At(i));
        Clear(all[i]);
    }

    private void Next()
    {
        if (loading || wanted == null || plan.Next(wanted) is not { } next) return;
        loading = true;
        decks.Load(wanted, next.File, next.At);
    }

    // True: play it on this deck. False: another place was chosen meanwhile, so nobody needs it now.
    public bool Loaded(string folder, string file, double at, out int deck)
    {
        (loading, deck) = (false, now);
        if (folder != wanted || all[now].File != null)
        {
            plan.Rest(folder, file, at);
            return false;
        }
        var free = all[now];
        (free.Folder, free.File, free.Level, free.Heard, free.Rests, free.FromStart) = (folder, file, 0, 0, false, at == 0);
        decks.Level(now, 0);
        decks.Play(now, at);
        return true;
    }

    // Whatever went wrong with it: it is not asked for again until the folder is read again.
    public void Broken(string file)
    {
        loading = false;
        plan.Failed(file);
    }
}
