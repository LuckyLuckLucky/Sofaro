using System.Globalization;
using System.Text;
using Sofaro.Core;

namespace Sofaro.Application;

// Library is the library after the import. With a problem nothing was changed. The caller takes Plan.Settings into the settings.
public sealed record PriorImportResult(PriorPlan Plan, LibrarySnapshot Library, string Report, string? Problem = null);

// Preview, then import. Runs on a worker, and not beside another import. Backup makes a checked copy of library.db and
// settings.json and throws if it cannot: then nothing is imported.
public sealed class LumenImport(IPriorStore store, Action backup, Func<string, bool> playedHere)
{
    public PriorPlan Preview(PriorData found, Settings settings, IReadOnlySet<PriorPair> chosen, PriorAnswers? answers = null) =>
        LumenPlan.Create(store.Load(), store.LoadPrior(), settings, found, chosen, playedHere, answers);

    // Plans again instead of trusting the preview, and once more after the copy: the player can change the library meanwhile.
    public PriorImportResult Run(PriorData found, Settings settings, IReadOnlySet<PriorPair> chosen, PriorAnswers? answers = null)
    {
        var library = store.Load();
        var plan = LumenPlan.Create(library, store.LoadPrior(), settings, found, chosen, playedHere, answers);
        if (plan.IsEmpty) return new(plan, library, LumenReport.Text(plan, done: true));
        try { backup(); }
        // Whatever went wrong: without a good copy nothing is touched.
        catch (Exception error)
        {
            return Failed($"The safety copy failed, so nothing was taken over. {error.Message}");
        }
        try
        {
            store.Change((now, rows) =>
            {
                library = now;
                plan = LumenPlan.Create(now, rows, settings, found, chosen, playedHere, answers);
                return (plan.Library, plan.Rows);
            });
        }
        catch (Exception error)
        {
            return Failed($"Nothing was taken over. {error.Message}");
        }
        return new(plan, library.With(plan.Library), LumenReport.Text(plan, done: true));

        PriorImportResult Failed(string problem) => new(plan, library, problem, problem);
    }
}

/// <summary>After new games were found: what waits for one of them joins it, without a press. The import has asked the player before, and only then something
/// waits. Runs on a worker.</summary>
public static class PriorArrivals
{
    // True: something came in. Throws an IOException when it could not be saved, then it waits on.
    public static bool Join(IPriorStore store, Func<string, bool> playedHere)
    {
        PriorRows waits = store.LoadPrior();
        if (waits.Waiting.Length == 0 || !Something(Plan(store.Load(), waits))) return false;
        bool came = false;
        store.Change((now, rows) =>
        {
            var plan = Plan(now, rows);
            came = Something(plan);
            return came ? (plan.Library, plan.Rows) : (LibraryChange.None, PriorRows.Empty);
        });
        return came;

        PriorPlan Plan(LibrarySnapshot library, PriorRows rows) => LumenPlan.Create(library, rows, new(), rows.Again, new HashSet<PriorPair>(), playedHere);
        static bool Something(PriorPlan plan) => plan.Rows.WaitingGone.Length > 0;
    }
}

// Lumen's settings go into settings.json and everything else into library.db, and Sofaro can end between the two. So they are
// noted in settings.json before the import begins. After that the library says whether it was done. Used on the main thread.
public static class OwedSettings
{
    // False: they could not be noted, and the import must not begin.
    public static bool Note(SettingsStore store, PriorPlan? preview, PriorSettings found) =>
        preview?.First != true || LumenPlan.Take(store.Current, found) == store.Current || store.Owe(found);

    // After an import that is saved. Taken is null when it brought no settings. Then the note stays: it still waits for its
    // first game, or an import before this one was saved without them.
    public static void Settle(SettingsStore store, Settings? taken)
    {
        // The player can have changed something else meanwhile.
        var next = (taken == null ? store.Current : store.Owed is { } old ? LumenPlan.Take(store.Current, old) : taken) with { OfferImport = false };
        if (taken != null) store.Settle(next);
        else
        {
            store.Change(next);
            store.Flush();
        }
    }

    // At the start. TookOver: the library holds what an import brought. True when the settings are other ones now.
    public static bool CatchUp(SettingsStore store, bool tookOver)
    {
        if (!tookOver || store.Owed is not { } old) return false;
        store.Settle(LumenPlan.Take(store.Current, old) with { OfferImport = false });
        return true;
    }
}

// The plan as plain text, before the import as a preview and afterwards as a report. It holds titles and folders of the
// player, so it is only shown or saved in the profile and never sent anywhere.
public static class LumenReport
{
    public static string Text(PriorPlan plan, bool done)
    {
        var text = new StringBuilder();
        var matched = plan.Lines.Where(l => l.GameId != null).ToArray();
        var open = plan.Lines.Where(l => l.GameId == null).ToArray();
        Line(plan.IsEmpty ? "Nothing new to take over." : done ? "Taken over from Lumen and Playnite:" : "This would be taken over from Lumen and Playnite:");
        Line($"{matched.Length} of {plan.Lines.Length} games were found in Sofaro.");

        Part("Titles", matched.Where(l => l.Title == PriorTitle.Taken), l => $"{l.Current} -> {l.Game.Title}");
        Part("Hidden", matched.Where(l => l.Hides).DistinctBy(l => l.GameId), l => l.Current!);
        Part("Play time", matched.Where(l => l.Seconds != 0), l => $"{l.Current}: {Time(l.Seconds)}");
        Part("Lists", matched.Where(l => l.NewLists is { Length: > 0 }), l => $"{l.Current}: {string.Join(", ", l.NewLists!)}");
        Part("Settings", plan.NewSettings, name => name);
        Part("Your own title in Sofaro stays", matched.Where(l => l.Title == PriorTitle.Kept), l => $"{l.Current} (there: {l.Game.Title})");
        Part(done ? "Other title there, not taken over" : "Other title there, only taken over if you choose it", matched.Where(l => l.Title == PriorTitle.Ask), l => $"{l.Current} (there: {l.Game.Title})");

        // An entry without anything of the player is not worth a line.
        Part(done ? "Is this the same game? Not answered yet" : "Is this the same game?", open.Where(l => l.Question != null), l => $"{Left(l)} -> {l.Question!.Title} in {l.Question.Folder}");
        var losing = open.Where(l => l.Question == null && (l.Game.Holds || l.Game.Seconds > 0)).ToArray();
        Part("Not found in Sofaro. Kept until the game is there", losing.Where(l => l.Match == PriorMatch.None && l.Game.Holds), Left);
        Part("Not found in Sofaro and played less than a minute, left out", losing.Where(l => l.Match == PriorMatch.None && !l.Game.Holds), Left);
        Part("Fits more than one game, not taken over", open.Where(l => l.Match == PriorMatch.Several && !l.Counted), Left);
        int silent = open.Count(l => l.Match == PriorMatch.None && l.Question == null) - losing.Count(l => l.Match == PriorMatch.None);
        if (silent > 0) Line($"\n{silent} more were not found and hold nothing of yours: never played, not hidden, on no list.");
        Part("Notes", plan.Twice > 0 ? [.. plan.Notes, PriorTwice.Text(plan.Twice)] : plan.Notes, note => note);
        return text.ToString();

        void Line(string line) => text.Append(line).Append('\n');

        void Part<T>(string title, IEnumerable<T> rows, Func<T, string> row)
        {
            var all = rows.ToArray();
            if (all.Length == 0) return;
            Line($"\n{title} ({all.Length})");
            foreach (var one in all) Line("  " + row(one));
        }

        static string Left(PriorLine line) => line.Game.Seconds > 0 ? $"{line.Game.Title}: {Time(line.Game.Seconds)}" : line.Game.Title;
    }

    private static string Time(long seconds)
    {
        var sign = seconds < 0 ? "-" : "";
        long minutes = Math.Abs(seconds) / 60;
        return minutes == 0 ? sign + "less than a minute"
            : string.Create(CultureInfo.InvariantCulture, $"{sign}{(minutes >= 60 ? $"{minutes / 60} h " : "")}{minutes % 60} min");
    }
}
