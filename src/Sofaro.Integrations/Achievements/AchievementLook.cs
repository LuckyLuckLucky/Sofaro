using System.Collections.Concurrent;
using Sofaro.Core;

namespace Sofaro.Integrations.Achievements;

/// <summary>One look at the achievements of one game: first what lies on this PC and what is kept, then what a service says. A new one for
/// every time the page is opened. The results are read from any thread. Only stopping throws.</summary>
/// <remarks>Read runs on a worker and gives what the files of the game say, and the question for the services, if one of them can know it.
/// Totals adds how many there are altogether. Online is null where nobody may ever be asked.</remarks>
public sealed class AchievementLook(Func<CancellationToken, (GameAchievements? Here, OnlineQuestion? Question)> read,
    Func<GameAchievements?, CancellationToken, Task<CountedAchievements>> totals, OnlineAchievements? online)
{
    public AchievementLook(Func<CancellationToken, (GameAchievements? Here, OnlineQuestion? Question)> read, Func<GameAchievements?, CancellationToken, Task<GameAchievements?>> totals, OnlineAchievements? online)
        : this(read, async (found, stop) => new CountedAchievements(await totals(found, stop).ConfigureAwait(false)), online) { }

    // So long the news of the files wait for those of a service.
    internal TimeSpan Patience { get; init; } = TimeSpan.FromSeconds(3);

    private readonly Lock sync = new();
    private readonly ConcurrentDictionary<string, string> pictures = new(StringComparer.OrdinalIgnoreCase);
    private GameAchievements? here;
    private OnlineQuestion? question;
    private OnlineAnswer? answer, open; // Open: the list everybody may see, for what the files of the game name only by an id. It needs no key.
    private volatile string[] near = [];
    private Task? first;
    private volatile KnownAchievements? now;
    private volatile bool looked;
    private int arrived;

    // Null: this game has none, as far as it is known yet. The same object until something new is known.
    public KnownAchievements? Now => now;
    // What is here was read.
    public bool Looked => looked;
    // What the files of the game said, for the news after the next session.
    public GameAchievements? Here { get { lock (sync) return here; } }
    // A question to a service that AfterGame did not wait for any longer. It ends with the same token.
    public Task Asks { get; private set; } = Task.CompletedTask;
    // Goes up with every picture that arrives.
    public int Arrived => Volatile.Read(ref arrived);
    public string? Picture(Achievement one) => one.Icon ?? pictures.GetValueOrDefault(one.Id);

    // Some milliseconds, and nobody is asked.
    public Task First(CancellationToken stop)
    {
        lock (sync) return first ??= Task.Run(async () =>
        {
            var (files, ask) = read(stop);
            lock (sync) (here, question) = (files, ask);
            var kept = online == null || ask == null ? null : await online.Look(ask with { MayAsk = false }, stop).ConfigureAwait(false);
            Take(() => answer = kept);
            looked = true;
        }, stop);
    }

    // MayAsk is the setting MayAskAchievements. Opened: the page or the list of this game is on the screen.
    public Task Ask(bool mayAsk, CancellationToken stop) => Ask(mayAsk, opened: true, played: false, stop);

    // What was earned since the game started, oldest first. Before is what its files said then, null when nobody looked. Opened: its page is
    // on the screen too.
    public async Task<Achievement[]> AfterGame(GameAchievements? before, DateTimeOffset started, bool mayAsk, bool opened, CancellationToken stop)
    {
        await First(stop).ConfigureAwait(false);
        var kept = answer;
        await Count(stop).ConfigureAwait(false);
        var service = Asks = Service(mayAsk, opened, played: true, stop);
        // What the files say can be told now. The service may still know more of them, but not for ever.
        if (News().Length == 0) await service.ConfigureAwait(false);
        else await Task.WhenAny(service, Task.Delay(Patience, stop)).ConfigureAwait(false);
        stop.ThrowIfCancellationRequested();
        return News();

        Achievement[] News() { lock (sync) return AchievementNews.AfterGame(started, (before, here), (Achievements(kept), Achievements(answer))); }
    }

    private async Task Ask(bool mayAsk, bool opened, bool played, CancellationToken stop)
    {
        await First(stop).ConfigureAwait(false);
        await Task.WhenAll(Count(stop), Service(mayAsk, opened, played, stop)).ConfigureAwait(false);
    }

    private async Task Count(CancellationToken stop)
    {
        var before = Here;
        var (all, addresses) = await totals(before, stop).ConfigureAwait(false);
        if (ReferenceEquals(all, before) && addresses is not { Count: > 0 }) return;
        if (all != null && online != null && addresses is { Count: > 0 }) all = online.WithKept(all, addresses);
        Take(() => (here, open) = (all, all != null && addresses is { Count: > 0 } ? new(OnlineState.Found, all) { Pictures = addresses } : null));
    }

    private async Task Service(bool mayAsk, bool opened, bool played, CancellationToken stop)
    {
        if (online == null || question is not { } ask || !mayAsk) return;
        var next = await online.Look(ask with { MayAsk = true, Opened = opened, JustPlayed = played }, stop).ConfigureAwait(false);
        Take(() =>
        {
            // Earned meanwhile: the grey picture is that of another state.
            if (answer is { } old)
                foreach (var (id, address) in old.Pictures)
                    if (next.Pictures.GetValueOrDefault(id) != address) pictures.TryRemove(id, out _);
            answer = next;
        });
    }

    // The ids of what is on the screen. Their pictures come first.
    public void Want(string[] ids) => near = ids;

    // Only while the list is on the screen. MayLook is the setting for looking up games, for the pictures that need no key.
    public async Task LoadPictures(bool mayAsk, CancellationToken stop, bool mayLook = false)
    {
        OnlineAnswer? from;
        lock (sync) from = Achievements(answer) is { } said && (here == null || said.Key == Now?.All?.Key) && mayAsk ? answer : mayLook ? open : null; // The service may be switched off while its last answer is still kept.
        if (online == null || from is not { Achievements: not null } shown) return;
        await online.LoadPictures(shown, true, (id, file) =>
        {
            lock (sync)
            {
                // It was asked for before the last answer.
                if ((ReferenceEquals(shown, open) ? shown : answer)?.Pictures.GetValueOrDefault(id) != shown.Pictures.GetValueOrDefault(id)) return;
                pictures[id] = file;
            }
            Interlocked.Increment(ref arrived);
        }, stop, () => near).ConfigureAwait(false);
    }

    // Without a key it is as if there were no service.
    private static GameAchievements? Achievements(OnlineAnswer? from) => from is { State: OnlineState.Found or OnlineState.Private } ? from.Achievements : null;

    private void Take(Action change)
    {
        lock (sync)
        {
            change();
            var service = Achievements(answer);
            var all = AchievementLists.One(here, service);
            // Of another list than the one that is shown nothing is said.
            bool shown = service != null && all?.Key == service.Key;
            var trouble = shown || here == null && answer?.State == OnlineState.Unknown ? answer!.Problem : null;
            now = all == null && trouble == null ? null : new(all, shown ? answer!.Seen : null, shown && answer!.Uncertain, trouble);
        }
    }
}
