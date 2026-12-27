using System.Text.Json;
using Sofaro.Core;
using Sofaro.Integrations.Covers;
using Sofaro.Integrations.Igdb;
using Sofaro.Integrations.Lookup;

namespace Sofaro.Integrations.Facts;

/// <summary>Igdb: its number there, when the texts of this game came from there. It is certain, a name is not.</summary>
public sealed record CoverWanted(string Name, uint? Steam, int? Igdb)
{
    // Which game it was asked for.
    internal string Key => Igdb is { } id ? FormattableString.Invariant($"igdb {id}") : Name;
}

/// <summary>Covers for games that have none from anywhere else: ports, and what libretro does not have. From IGDB by the number of the game, then from SteamGridDB by exactly the same name. Like
/// GridArt only with a key of the player, only for the game somebody looks at, and once. They lie in a folder of their own and are shown last, so one of the player or a found one always
/// wins, and nothing of theirs is touched.</summary>
public sealed class MoreCovers : IDisposable
{
    public const string Folder = "more-covers";
    private const int AgainDays = 30;
    private static readonly TimeSpan Rests = TimeSpan.FromMilliseconds(600), AfterTrouble = TimeSpan.FromMinutes(5);
    private sealed record Note(DateOnly Asked, string Name);

    private readonly GridClient grid;
    private readonly IgdbClient igdb;
    private readonly WebSource pictures;
    private readonly TimeProvider clock;
    private readonly string folder;
    private readonly CancellationTokenSource stop = new();
    private readonly Dictionary<(string, CoverWanted), long?> known = []; // When it went wrong, null: there was an answer.
    private ((string Game, CoverWanted Question) Of, long Since) wanted;
    private ((string Game, CoverWanted Question) Of, Task<Answer> Work)? worker;
    private volatile bool allowed;

    // Lost: the wrong cover is gone, and the right one could not be asked for. Both count: read it anew, and ask again later.
    private enum Answer { Trouble, Nothing, Changed, Lost }

    public MoreCovers(HttpClient http, TimeProvider clock, string profile, ISecretStore secrets) => (grid, igdb, pictures, this.clock, folder) = (new(http, clock, secrets), new(http, clock, secrets),
        // It needs no key.
        new(http, clock, new("IGDB", ["images.igdb.com"], TimeSpan.FromSeconds(60), TimeSpan.FromMilliseconds(100), 1, 16 * 1024 * 1024)), clock, Path.Combine(profile, Folder));

    /// <summary>Asked in every picture for the game that is looked at, and never waits. Has: whether it has a cover from anywhere else, asked beside the screen. The id of a game whose cover has
    /// to be read again, null: nothing has changed.</summary>
    public string? Look(string game, CoverWanted question, bool online, Func<bool> has)
    {
        allowed = online;
        string? changed = null;
        if (worker is { Work.IsCompleted: true } done)
        {
            worker = null;
            var answer = done.Work.IsCompletedSuccessfully ? done.Work.Result : Answer.Trouble;
            // Only the last question of a game counts. What was answered before it was about other files.
            foreach (var before in known.Keys.Where(one => one.Item1 == done.Of.Game).ToArray()) known.Remove(before);
            known[done.Of] = answer is Answer.Trouble or Answer.Lost ? clock.GetTimestamp() : null;
            if (answer is Answer.Changed or Answer.Lost) changed = done.Of.Game;
        }
        var of = (game, question);
        if (wanted.Of != of) wanted = (of, clock.GetTimestamp());
        bool open = !known.TryGetValue(of, out var failed) || failed is { } at && clock.GetElapsedTime(at) >= AfterTrouble;
        // Who only passes by asks nobody.
        if (worker == null && online && open && !stop.IsCancellationRequested && clock.GetElapsedTime(wanted.Since) >= Rests) worker = (of, Task.Run(() => Ask(game, question, has)));
        return changed;
    }

    private async Task<Answer> Ask(string game, CoverWanted question, Func<bool> has)
    {
        // A key can be given while Sofaro runs. Until then nobody is asked, and nothing is remembered.
        if (!grid.HasKey && !(igdb.HasKey && question.Igdb != null)) return Answer.Trouble;
        bool gone = false;
        try
        {
            var stem = Path.Combine(folder, CoverPalette.FileStem(game));
            var (note, png, jpg) = (stem + ".json", stem + ".png", stem + ".jpg");
            var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
            var last = CacheFile.Read<Note>(note);
            // The player has said that it is another game. Its cover was the wrong one then.
            if (last != null && last.Name != question.Key)
            {
                gone = File.Exists(png) || File.Exists(jpg);
                File.Delete(png);
                File.Delete(jpg);
                File.Delete(note);
                last = null;
            }
            var otherwise = gone ? Answer.Changed : Answer.Nothing;
            if (has() || last != null && (File.Exists(png) || File.Exists(jpg) || Math.Abs(today.DayNumber - last.Asked.DayNumber) < AgainDays)) return otherwise;
            foreach (var place in new[] { OfIgdb, (Func<CoverWanted, Task<(WebResult, WebAnswer?)>>)OfGrid })
            {
                var (result, found) = await place(question).ConfigureAwait(false);
                if (result is WebResult.Later || found?.Result == WebResult.Later || !allowed) return gone ? Answer.Lost : Answer.Trouble;
                if (found is not { } picture) continue;
                if (picture.Result == WebResult.Found && Picture.Check(picture.Body) == PictureState.Fine)
                {
                    // The note first: without one nobody would know later which game the picture is of. Without a day: when the picture cannot be kept, it is asked for again.
                    CacheFile.Write(note, new Note(default, question.Key));
                    CacheFile.Write(Picture.IsPng(picture.Body) ? png : jpg, picture.Body);
                    return Answer.Changed;
                }
            }
            CacheFile.Write(note, new Note(today, question.Key));
            return otherwise;
        }
        // A full disk or a file that is held. The game keeps its plain case.
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return gone ? Answer.Lost : Answer.Trouble; }
    }

    // One without a key has none.
    private async Task<(WebResult, WebAnswer?)> OfIgdb(CoverWanted question)
    {
        if (question.Igdb is not { } id || !igdb.HasKey) return (WebResult.NotFound, null);
        if (await igdb.Ask("covers", FormattableString.Invariant($"fields image_id; where game = {id}; limit 1;"), stop.Token).ConfigureAwait(false) is not { } answer) return (WebResult.Later, null);
        // It becomes a part of an address.
        var name = answer.Where(one => one.ValueKind == JsonValueKind.Object).Select(one => one.Text("image_id")).FirstOrDefault(name => name is { Length: > 0 and < 60 } && name.All(char.IsAsciiLetterOrDigit));
        return name == null ? (WebResult.NotFound, null) : (WebResult.Found, await pictures.Get(new($"https://images.igdb.com/igdb/image/upload/t_cover_big_2x/{name}.jpg"), stop.Token).ConfigureAwait(false));
    }

    private async Task<(WebResult, WebAnswer?)> OfGrid(CoverWanted question)
    {
        if (!grid.HasKey) return (WebResult.NotFound, null);
        var (result, address) = await grid.Cover(new(question.Name, question.Steam), stop.Token).ConfigureAwait(false);
        return (result == WebResult.Denied ? WebResult.Later : result, address == null ? null : await grid.Picture(address, stop.Token).ConfigureAwait(false));
    }

    public void Dispose()
    {
        stop.Cancel();
        try { worker?.Work.Wait(2000); }
        catch (AggregateException) { }
    }
}
