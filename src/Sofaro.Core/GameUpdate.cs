using System.Globalization;
using System.Text.RegularExpressions;

namespace Sofaro.Core;

// One piece of news of a game on Steam. Patch: its makers have marked it as the notes of an update.
public sealed record PatchNews(string Title, DateOnly Date, bool Patch);

// An update that the files of a game on this PC are probably older than. Files: from when the newest of them is.
public sealed record GameUpdate(string Title, DateOnly Date, DateOnly Files)
{
    // A port: both versions are known, so nothing is guessed. Title is then the name of the new one, and Files says nothing.
    public string? Installed { get; init; }
    public string? Latest { get; init; }
    // What has changed, as plain text.
    public string? Notes { get; init; }

    // The row in the details. By the dates it is a guess, and the text says so.
    public string Row => Latest != null ? Say.It($"{Latest}, you have {Installed}") : Say.It($"Probably since {Day(Date)}");
    public string Help => Latest != null ? Say.It($"{Latest} came out on {Day(Date)}, and {Installed} lies on this PC. The launcher you got the game from can update it.") : Say.It($"Steam tells of \"{Title}\" on {Day(Date)}, and your files are from {Day(Files)}. Sofaro only compares the dates, so it can be wrong.");

    private static string Day(DateOnly day) => day.ToString("d MMM yyyy", CultureInfo.InvariantCulture);
}

/// <summary>Whether a game that no launcher keeps up to date has a newer version. After Lumen 1.5 (UpdateScanner.cs).</summary>
public static partial class UpdateRule
{
    // News can come a little later than the files, and clocks differ.
    private const int Close = 2;

    // Refused: the player does not want to hear of anything up to that day.
    public static GameUpdate? Of(IReadOnlyCollection<PatchNews> news, DateOnly files, DateOnly? refused = null) => Newest(news) is { } last && last.Date.DayNumber > files.DayNumber + Close
        && (refused == null || last.Date > refused) ? new(last.Title, last.Date, files) : null;

    // Whether one version comes after another: "v1.2" and "1.2.0" are the same. By their numbers only, and in doubt it is not newer.
    public static bool Newer(string latest, string installed)
    {
        if (Numbers(latest) is not { } there || Numbers(installed) is not { } here) return false;
        for (int i = 0; i < Math.Max(there.Length, here.Length); i++)
            if (there.ElementAtOrDefault(i) != here.ElementAtOrDefault(i)) return there.ElementAtOrDefault(i) > here.ElementAtOrDefault(i);
        return false;

        // A day like 20261203 is another way of counting than 1.2.
        static long[]? Numbers(string version) => new[] { Marked(), Pointed(), Version() }.Select(one => one.Match(version)).FirstOrDefault(one => one.Success) is { } found && found.Value.Split('.').Select(long.Parse).ToArray() is var all && all[0] < 100_000 ? all : null;
    }

    // "Zelda64Recomp-v1.2.2": the numbers behind the v, then those with a point, then any.
    [GeneratedRegex(@"(?<=(^|[^a-z0-9])v\.?)\d{1,9}(\.\d{1,9}){0,4}", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)] private static partial Regex Marked();
    [GeneratedRegex(@"\d{1,9}(\.\d{1,9}){1,4}", RegexOptions.CultureInvariant)] private static partial Regex Pointed();
    [GeneratedRegex(@"\d{1,9}", RegexOptions.CultureInvariant)] private static partial Regex Version();

    // Whoever marks the notes of updates marks all of them. Without any marks the words have to do.
    public static PatchNews? Newest(IReadOnlyCollection<PatchNews> news) => (news.Any(one => one.Patch) ? news.Where(one => one.Patch) : news.Where(one => About().IsMatch(one.Title) && !Loud().IsMatch(one.Title)))
        .MaxBy(one => one.Date);

    [GeneratedRegex(@"\b(patch|update|updated|hotfix|hot-fix|fix|fixes|changelog|patch ?notes|release notes|v\d+(\.\d+)+|version \d|build \d)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex About();
    // An update on the way, on sale or about something else.
    [GeneratedRegex(@"\b(now available|available now|out now|sale|trailer|coming|soon|anniversary|announc|dlc|soundtrack|merch|contest|giveaway|stream|road ?map|dev(eloper)?s? ?(diary|blog|update|log)|community update|preview|teaser|enforcement|event)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex Loud();
}
