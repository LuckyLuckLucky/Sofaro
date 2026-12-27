using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Sofaro.Core;

// Id stays, because favourites and sessions carry it. The first one is "": everything from before the profiles belongs to it.
// MaxAge: only games up to that age. 0 is all of them.
public sealed record PlayerProfile(string Id, string Name, int MaxAge = 0)
{
    public bool Limited => MaxAge > 0;
    // The list in the library that holds the favourites of this profile.
    public string Favourites => Id == "" ? GameLists.FavouriteList : Profiles.ListMark + Id;
}

/// <summary>The people who play on this PC. Each has favourites, hours and an age limit of their own; games, saves and settings are the same for all. A
/// profile with a limit is left only with a code. That keeps a child in it and is no lock: whoever can use Windows can open any game there.</summary>
public sealed class Profiles
{
    public const string ListMark = "profile:";
    public const int Most = 8, LongestName = 24, ShortestCode = 4, LongestCode = 20;
    public static readonly int[] Ages = [0, 6, 12, 16, 18];
    private const int Rounds = 100_000;

    private sealed record Content(int Version, string Active, PlayerProfile[] All, string? Salt, string? Code);

    private readonly string path, twin;
    private Content now;
    private bool damaged; // The twin was read instead of it.
    private byte[]? seen; // The file as this Sofaro has read or written it last. Null: there was none.

    // Damaged or of a newer Sofaro: it stays as it is, and nothing is changed or saved.
    public bool Broken { get; private set; }

    public Profiles(string folder)
    {
        path = Path.Combine(folder, "profiles.json");
        twin = Path.Combine(folder, "profiles.twin.json");
        now = new(1, "", [new("", "")], null, null);
        // Without the first file the second one still says who plays here, and which limit holds.
        if (!File.Exists(path) && !File.Exists(twin)) return;
        var (read, newer) = Read(path, out seen);
        // Damaged: the second one says the same, so a child stays where it was.
        if (read == null && !newer) damaged = (read = Read(twin, out _).Read) != null;
        if (read == null)
        {
            Broken = true;
            return;
        }
        now = read.All.Any(one => one.Id == read.Active) ? read : read with { Active = "" };
        Forget(folder);
    }

    // Other: it cannot be read now, or a newer Sofaro wrote it. Then the second one is not asked, because nobody knows whether it says the same.
    private static (Content? Read, bool Other) Read(string file, out byte[]? data)
    {
        data = null;
        for (int tries = 0; ; tries++)
            try
            {
                var read = JsonSerializer.Deserialize<Content>(data = File.ReadAllBytes(file));
                if (read is { Version: > 1 }) return (null, true);
                return (read is { Version: 1, Active: not null, All.Length: > 0 and <= Most } && read.All.All(one => one is { Id: not null, Name: not null } && Ages.Contains(one.MaxAge)) &&
                    read.All.Select(one => one.Id).Distinct(StringComparer.Ordinal).Count() == read.All.Length && read.All.Count(one => one.Id == "") == 1 && !read.All.First(one => one.Id == "").Limited ? read : null, false);
            }
            catch (Exception error) when (error is JsonException or NotSupportedException or FileNotFoundException) { return (null, false); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // A scanner holds it for a moment.
                if (tries == 10) return (null, true);
                Thread.Sleep(50);
            }
    }

    // Whoever has forgotten the code puts a file with this name into the data folder. Only the code goes, so nobody loses favourites or hours.
    public const string Forgotten = "forgot-code";
    private void Forget(string folder)
    {
        try
        {
            // Windows hides that a new text file ends with ".txt".
            var asked = new[] { Forgotten, Forgotten + ".txt" }.Select(name => Path.Combine(folder, name)).Where(File.Exists).ToArray();
            if (asked.Length > 0 && Save(now with { Salt = null, Code = null })) foreach (var one in asked) File.Delete(one);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { } // The code is gone, and the next start tries again.
    }

    public PlayerProfile[] All => now.All;
    public PlayerProfile Active => now.All.First(one => one.Id == now.Active);
    public bool HasCode => now.Code != null;

    // A profile with a limit is left only with the code. To another one with the same or a lower limit nobody has to be asked.
    public bool NeedsCode(string id) => Active.Limited && HasCode && now.All.First(one => one.Id == id) is var next && (!next.Limited || next.MaxAge > Active.MaxAge);

    // Every change says whether it was saved. What could not be saved has not happened.
    public bool Choose(string id) => now.All.Any(one => one.Id == id) && Save(now with { Active = id });
    public bool Add(string name, string id) => now.All.Length < Most && Clean(name) is { } fine && now.All.All(one => one.Id != id) && Save(now with { All = [.. now.All, new(id, fine)] });
    public bool Rename(string id, string name) => Clean(name) is { } fine && Save(now with { All = [.. now.All.Select(one => one.Id == id ? one with { Name = fine } : one)] });
    // The first one is the one of the grown-up and never gets a limit, and without a code a limit would keep nobody. Not for the one that is open: its games
    // are on the screen already, so it would look closed and be open.
    public bool Limit(string id, int age) => id != "" && (age == 0 || id != now.Active) && Ages.Contains(age) && (age == 0 || HasCode) && Save(now with { All = [.. now.All.Select(one => one.Id == id ? one with { MaxAge = age } : one)] });
    // Its favourites and its hours stay where they are, only nobody sees them any more.
    public bool Remove(string id) => id != "" && Save(now with { Active = now.Active == id ? "" : now.Active, All = [.. now.All.Where(one => one.Id != id)] });

    public bool SetCode(string code)
    {
        if (!Fits(code)) return false;
        var salt = RandomNumberGenerator.GetBytes(16);
        return Save(now with { Salt = Convert.ToBase64String(salt), Code = Convert.ToBase64String(Mixed(code, salt)) });
    }

    public static bool Fits(string code) => code.Trim().Length is >= ShortestCode and <= LongestCode;

    // Takes some 20 ms, so that nobody tries them all.
    public bool Knows(string code)
    {
        if (now is not { Salt: { } salt, Code: { } right }) return true;
        try { return CryptographicOperations.FixedTimeEquals(Mixed(code, Convert.FromBase64String(salt)), Convert.FromBase64String(right)); }
        catch (FormatException) { return false; }
    }

    // Capitals and spaces around it do not count: it is typed with a controller.
    private static byte[] Mixed(string code, byte[] salt) => Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(code.Trim().ToLowerInvariant()), salt, Rounds, HashAlgorithmName.SHA256, 32);

    private static string? Clean(string name) => string.Concat(name.Where(c => !char.IsControl(c))).Trim() is { Length: > 0 } fine ? fine.Length > LongestName ? fine[..LongestName].TrimEnd() : fine : null;

    private bool Save(Content next)
    {
        if (Broken) return false;
        var part = path + ".part";
        try
        {
            // Another Sofaro can have the same folder open. One writes at a time, and nobody over something that they have not read: a profile that was made there would be
            // gone, and its favourites and hours with it. Then nothing is saved here until the next start.
            using var turn = new FileStream(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
            var there = File.Exists(path) ? File.ReadAllBytes(path) : null;
            if (there == null ? seen != null : seen == null || !there.AsSpan().SequenceEqual(seen)) return false;
            using (var file = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(file, next);
                file.Flush(flushToDisk: true);
            }
            // Copied and not moved: without the file for a moment, a power cut would open everything.
            if (damaged && File.Exists(path)) File.Copy(path, $"{path}.damaged-{Guid.NewGuid():N}");
            var content = File.ReadAllBytes(part);
            File.Copy(part, twin + ".part", true);
            File.Move(part, path, true);
            (now, damaged, seen) = (next, false, content);
            try { File.Move(twin + ".part", twin, true); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { TryDelete(twin); } // Better none than an older one.
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
    }

    private static void TryDelete(string file)
    {
        try { File.Delete(file); } catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }
}

/// <summary>From which age a game is, by the ratings that are printed on it. Marks are the numbers under which IGDB keeps them (age_rating_categories).</summary>
public static class AgeRating
{
    // For the option of one game: the grown-up has decided, whatever the rating says.
    public const string Option = "ForLimited", Yes = "yes", No = "no";

    // Who rates, and the age of each mark. Those of Germany and Europe first: they name an age, and Sofaro's steps are theirs.
    private static readonly (int Mark, int Age)[][] Boards =
    [
        [(18, 0), (19, 6), (20, 12), (21, 16), (22, 18)],                      // USK
        [(8, 3), (9, 7), (10, 12), (11, 16), (12, 18)],                        // PEGI
        [(2, 3), (3, 6), (4, 10), (5, 13), (6, 17), (7, 18)],                  // ESRB
        [(13, 0), (14, 12), (15, 15), (16, 17), (17, 18)],                     // CERO
        [(23, 0), (24, 12), (25, 15), (40, 18), (26, 18)],                     // GRAC
        [(28, 0), (29, 10), (30, 12), (31, 14), (32, 16), (33, 18)],           // CLASS_IND
        [(34, 0), (35, 8), (36, 15), (37, 15), (38, 18), (39, 18)]             // ACB
    ];

    // Null: nobody has rated it, as far as is known. Two editions can have two marks of one board, then the higher one counts.
    public static int? Of(IReadOnlyCollection<int>? marks)
    {
        if (marks == null) return null;
        foreach (var board in Boards)
            if (board.Where(one => marks.Contains(one.Mark)).Select(one => (int?)one.Age).Max() is { } age) return age;
        return null;
    }

    // Of a game and all that were joined into it: any of them can be started. So the highest age counts.
    public static int? Highest(IEnumerable<int?> ages) => ages.Max();

    // "Yes" counts only for the game itself, "no" also for a part of it.
    public static string? Said(string? own, IEnumerable<string?> parts) => own == No || parts.Contains(No) ? No : own;

    // What nobody has rated is not shown to a child. PEGI says 7 where the limit is 6, and 13 is close enough to 12. 17 is not 16.
    public static bool Fits(int? age, int limit, string? said) => limit <= 0 || said switch { Yes => true, No => false, _ => age is { } from && from <= (limit is 6 or 12 ? limit + 1 : limit) };
}
