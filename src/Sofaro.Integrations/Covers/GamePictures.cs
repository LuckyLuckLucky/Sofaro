using System.Text;
using Sofaro.Core;
using Sofaro.Integrations.Lookup;

namespace Sofaro.Integrations.Covers;

// Under which names the collection may have pictures of a game. Asked stands for the question they were found with. No names:
// the collection does not know the game.
public sealed record PictureNames(string Asked, string Collection, string[] Names)
{
    // On this day there was no picture under any of the names. A server that has lost its pictures says the same, so it is asked
    // again after a month.
    public DateOnly? None { get; init; }
    // No names: on this day the list did not have the game. The lists are renewed every month, so then it is looked up again.
    public DateOnly? Missed { get; init; }
    internal bool Due(DateOnly today) => Names.Length == 0 && !(Missed is { } day && Math.Abs(today.DayNumber - day.DayNumber) < 30);
    internal bool Known(DateOnly today) => Names.Length > 0 && !(None is { } day && Math.Abs(today.DayNumber - day.DayNumber) < 30);

    // Handhelds have square points, consoles on an old television had none.
    public bool Handheld => Collection.Contains("Game Boy") || Collection.Contains("Nintendo DS") || Collection.Contains("3DS") || Collection.Contains("Game Gear") || Collection.Contains("Lynx") ||
        Collection.Contains("Neo Geo Pocket") || Collection.Contains("WonderSwan") || Collection.Contains("Portable") || Collection.Contains("Vita") || Collection.Contains("Virtual Boy") || Collection.Contains("Pokemon Mini");

    // The number goes up when names are chosen in another way. Then all are looked up again.
    private const string Rule = "2|";
    internal static string Question(string text) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(Rule + text)))[..16];
}

/// <summary>Title screen and a scene of a game, for games without a video. Loaded when the player asks for them and then kept in
/// the profile. A picture that does not exist is no error.</summary>
public sealed class GamePictures(HttpClient http, TimeProvider clock, string profile)
{
    private const int Links = 3;
    private static readonly (string Folder, string End)[] Kinds = [("Named_Titles", ".title.png"), ("Named_Snaps", ".scene.png")];
    // Neither sleeps after trouble: the player asks here, and a short break of the network is over at the next press.
    // The first one gets little time. When it hangs, the second one still has some before the stage gives up.
    private readonly WebSource server = new(http, clock, new("libretro", ["thumbnails.libretro.com"], TimeSpan.FromSeconds(2.5), TimeSpan.Zero, 2, 16 * 1024 * 1024, int.MaxValue));
    private readonly WebSource repository = new(http, clock, new("GitHub pictures", ["raw.githubusercontent.com"], TimeSpan.FromSeconds(5), TimeSpan.Zero, 2, 16 * 1024 * 1024, int.MaxValue));
    private readonly HashSet<string> none = new(StringComparer.Ordinal); // Asked in this session, and they do not exist.

    private string Place(string id, string end) => Place(profile, id, end);
    private static string Place(string profile, string id, string end) => Path.Combine(profile, "lookup", "pictures", CoverPalette.FileStem(id) + end);

    // Beside every picture lies what it shows.
    private static string From(string place) => Path.ChangeExtension(place, ".from");

    // Before the names of a game change: pictures nobody knows anything about were loaded with the old ones.
    internal static void Learn(string profile, string id, PictureNames before)
    {
        foreach (var place in Kinds.Select(kind => Place(profile, id, kind.End)).Where(place => File.Exists(place) && !File.Exists(From(place)))) Note(place, before);
    }

    private static void Note(string place, PictureNames names)
    {
        try { PictureOrigin.Of(names.Collection, names.Names).Write(From(place)); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { } // Then the picture counts as right.
    }

    // Only a picture that shows another game for sure is not right.
    private static bool Right(string place, PictureNames names)
    {
        if (PictureOrigin.Read(From(place)) is { } from) return from.Is(PictureOrigin.Of(names.Collection, names.Names));
        Note(place, names);
        return true;
    }

    // Also without internet.
    public static bool Has(string profile, string id) => Kinds.Any(kind => File.Exists(Place(profile, id, kind.End)));

    // Those that are here, without asking anybody.
    public static byte[][] Kept(string profile, string id) => [.. Kinds.Select(kind => Place(profile, id, kind.End)).Where(File.Exists).Select(File.ReadAllBytes).Where(kept => Picture.Check(kept) == PictureState.Fine)];

    // Title screen first, then the scene. The same picture twice is one. Without online only what is kept.
    // None: every place was asked, and there is no picture of this game.
    public async Task<(byte[][] Pictures, bool None)> Load(string id, PictureNames? names, bool online, CancellationToken stop)
    {
        var found = await Task.WhenAll(Kinds.Select(kind => Task.Run(() => One(id, kind, names, online, stop), stop))).ConfigureAwait(false);
        var pictures = found.Select(one => one.Picture).OfType<byte[]>().ToArray();
        return (pictures is [var a, var b] && a.AsSpan().SequenceEqual(b) ? [a] : pictures, found.All(one => one.None));
    }

    private async Task<(byte[]? Picture, bool None)> One(string id, (string Folder, string End) kind, PictureNames? names, bool online, CancellationToken stop)
    {
        var place = Place(id, kind.End);
        // The picture of a game that was corrected stays until there is another one.
        byte[]? kept = null;
        try
        {
            if (File.Exists(place) && File.ReadAllBytes(place) is var data && Picture.Check(data) == PictureState.Fine) kept = data;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return default; }
        if (kept != null && (names is not { Names.Length: > 0 } || Right(place, names)) || !online || names == null) return (kept, false);
        foreach (var name in names.Names)
        {
            var asked = $"{names.Collection}/{kind.Folder}/{name}";
            lock (none) if (none.Contains(asked)) continue;
            var (result, picture) = await Fetch(names.Collection, kind.Folder, name, stop).ConfigureAwait(false);
            if (result == WebResult.Later) return (kept, false);
            if (picture == null)
            {
                lock (none) none.Add(asked);
                continue;
            }
            try
            {
                CacheFile.Write(place, picture);
                Note(place, names);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { } // It is shown anyway.
            return (picture, false);
        }
        return (kept, kept == null);
    }

    private async Task<(WebResult, byte[]?)> Fetch(string collection, string folder, string name, CancellationToken stop)
    {
        var answer = await server.Get(Address("https://thumbnails.libretro.com/", collection, folder, name), stop).ConfigureAwait(false);
        if (answer.Result == WebResult.Found && Picture.Check(answer.Body) == PictureState.Fine)
        {
            server.Works();
            return (WebResult.Found, answer.Body);
        }
        // Here a link is only a text with the name of the other picture.
        for (int i = 0; i <= Links; i++)
        {
            answer = await repository.Get(Address("https://raw.githubusercontent.com/libretro-thumbnails/", LibretroCovers.Repository(collection) + "/HEAD", folder, name), stop).ConfigureAwait(false);
            if (answer.Result == WebResult.Later) return (WebResult.Later, null);
            if (answer.Result != WebResult.Found) break;
            repository.Works();
            switch (Picture.Check(answer.Body))
            {
                case PictureState.Fine: return (WebResult.Found, answer.Body);
                case PictureState.Cut: return (WebResult.Later, null);
            }
            if (LibretroCovers.Target(answer.Body) is not { } target) break;
            name = target;
        }
        return (WebResult.NotFound, null);
    }

    private static Uri Address(string start, string place, string folder, string name) =>
        new(start + string.Join('/', place.Split('/').Select(Uri.EscapeDataString)) + $"/{folder}/" + Uri.EscapeDataString(name) + ".png");
}
