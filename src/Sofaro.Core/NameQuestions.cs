namespace Sofaro.Core;

// One game of a database that may be the one of the player.
public sealed record NameHit(string Id, string Name)
{
    public int? Year { get; init; }
    public string? Maker { get; init; }

    // Year and maker were asked for, also when there are none.
    public bool Detailed { get; init; }
}

// What a search found in a database for a game that was called Title then. Sure is the one it is by the rules. Without one, Near holds
// those that may be meant, the nearest first. Several: they all have the very same name, so none of them is nearer.
// All of it can be found again at any time. What the player answered is a DatabaseChoice, and that is kept in the library.
public sealed record NameFinding(string GameId, string Source, string Title, NameHit? Sure, NameHit[] Near, bool Several = false)
{
    // The player was told once that there is a question about this game.
    public bool Told { get; init; }

    // The database no longer has this entry, since that day.
    public string? GoneId { get; init; }
    public DateOnly? GoneSince { get; init; }

    // The console it was looked up for, as the player calls it. Null when the database has only one list.
    public string? Console { get; init; }

    // The question and the day of the list it was looked up in. As long as both are the same, looking again finds the same.
    public string? Key { get; init; }
}

// Known: Use says which one it is. Ask: the player can say which of Hits it is. Nothing: nothing comes near, but the player can type a
// name. Silent: there is nothing to ask now.
public enum NameStand { Known, Ask, Nothing, Silent }

public sealed record NameState(NameStand Stand, string? Use, NameHit[] Hits);

// The one place that decides whether Sofaro takes an entry of a database, asks, or keeps quiet.
public static class NameRules
{
    public const int Month = 30;
    private static readonly NameState Silent = new(NameStand.Silent, null, []);

    // Only another spelling is no other title.
    public static bool SameTitle(string a, string b) => a == b || NameKey.Of(a) is { Length: > 0 } key && key == NameKey.Of(b);

    // One that is not known is no reason to ask again.
    public static bool SameConsole(string? a, string? b) => a == null || b == null || Consoles.Family(a).Equals(Consoles.Family(b), StringComparison.OrdinalIgnoreCase);

    // Title is how the game is called now. Finding is null as long as nobody looked.
    public static NameState Decide(string title, NameFinding? finding, DatabaseChoice? choice, DateOnly today)
    {
        // Looked up under another title. That says nothing about this one.
        if (finding != null && !SameTitle(finding.Title, title)) finding = null;
        if (choice?.Entry is { } entry)
        {
            // Above every rule. Only when the database has lost it for a month, the player can say it anew.
            if (finding?.GoneId == entry && finding.GoneSince is { } since && Passed(since, today) && Unseen(finding, [entry]) is { Length: > 0 } others) return new(NameStand.Ask, entry, others);
            return new(NameStand.Known, entry, []);
        }
        if (finding == null) return Silent;
        string[] refused = choice?.Refused ?? [];
        if (choice != null && SameTitle(choice.Asked, title) && SameConsole(choice.Console, finding.Console))
        {
            // "None of these" holds for what was shown. Only one that comes nearer is worth another question.
            if (!Passed(choice.Day, today)) return Silent;
            var hits = Unseen(finding, refused);
            return hits.Length > 0 && (finding.Several || !refused.Contains(All(finding).First().Id)) ? new(NameStand.Ask, null, hits) : Silent;
        }
        // Under the new title or on another console the rules count again, but what the player once refused is never taken without a question.
        if (finding.Sure is { } sure && !refused.Contains(sure.Id)) return new(NameStand.Known, sure.Id, []);
        NameHit[] all = [.. All(finding)];
        return new(all.Length > 0 ? NameStand.Ask : NameStand.Nothing, null, all);
    }

    // The answer to a question as it was on the screen. It also remembers what stood beside it, and only that: what a search has found
    // since then, the player has never seen.
    public static DatabaseChoice Take(NameEntry shown, NameHit hit, DatabaseChoice? before, DateOnly today) =>
        new(shown.Key.GameId, shown.Key.Source, hit.Id, hit.Name, shown.Title, [.. Seen(shown, before).Where(id => id != hit.Id)], today) { Console = shown.Console };

    public static DatabaseChoice None(NameEntry shown, DatabaseChoice? before, DateOnly today) =>
        new(shown.Key.GameId, shown.Key.Source, null, null, shown.Title, Seen(shown, before), today) { Console = shown.Console };

    // Hidden games, joined ones, those that are no longer here, and games that are here only as a port are never asked about.
    public static HashSet<string> MayAsk(LibrarySnapshot library)
    {
        var resolve = library.Resolver();
        var ids = Places(library, new(library)).Select(place => resolve(place.GameId)).ToHashSet(StringComparer.Ordinal);
        ids.IntersectWith(library.Games.Where(game => !game.Hidden).Select(game => game.Id));
        return ids;
    }

    // What stands on the shelf, also when its drive is away, without the ports.
    internal static IEnumerable<StoredInstallation> Places(LibrarySnapshot library, LibraryPlaces places) => library.Installations.Where(place =>
        !place.Hidden && place.Source != LibrarySources.Recomp && place.State is InstallState.Ready or InstallState.Partial or InstallState.Offline && !places.GaveWay(place));

    private static string[] Seen(NameEntry shown, DatabaseChoice? before) =>
        [.. (before != null && SameTitle(before.Asked, shown.Title) && SameConsole(before.Console, shown.Console) ? before.Entry is { } old ? before.Refused.Append(old) : before.Refused : []).Concat(shown.Hits.Select(hit => hit.Id)).Distinct(StringComparer.Ordinal)];

    internal static IEnumerable<NameHit> All(NameFinding finding) => finding.Sure is { } sure ? finding.Near.Prepend(sure) : finding.Near;
    private static NameHit[] Unseen(NameFinding finding, string[] seen) => [.. All(finding).Where(hit => !seen.Contains(hit.Id))];

    // A clock that was wrong must not keep a question away for years.
    private static bool Passed(DateOnly since, DateOnly today) => Math.Abs(today.DayNumber - since.DayNumber) >= Month;
}
