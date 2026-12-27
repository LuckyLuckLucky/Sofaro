using System.Globalization;
using Godot;
using Sofaro.Application;
using Sofaro.Core;
using Sofaro.Integrations.Facts;
using Sofaro.Integrations.Lumen;
using Sofaro.Platform.Windows;
using Sofaro.Storage;

namespace Sofaro.Shell;

// Reads Playnite's library and takes it over, one thing at a time and beside the screen. Used only on the main thread.
// AppData is the folder that holds "Playnite"; tests give their own.
internal sealed class LumenJob(string folder, string? appData, LibraryFile file, LibraryBook book, PlayniteCovers covers, FactsFile facts)
{
    private sealed record Found(LumenState State, PriorData? Data, PlayniteFolder? Folder = null);

    private readonly PriorStore store = new(book, file);
    private Task<Found>? reading;
    private Task<(LumenState State, Settings? Settings)>? importing;
    private PriorData? data;
    private PlayniteFolder? playnite;
    private bool searching, stale;

    internal static PlayniteFolder? Find(string? appData) =>
        PlayniteFolder.Find(appData ?? System.Environment.GetFolderPath(System.Environment.SpecialFolder.ApplicationData),
            appData == null && OperatingSystem.IsWindows() ? PlayniteProgram.Folder() : null);

    // Only whether there is a library. Playnite may be open. On a worker, because its drive can sleep.
    internal static bool Exists(string? appData)
    {
        try { return Find(appData) != null; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
    }

    // Null until something was found: then there is nothing to offer.
    internal LumenState? State { get; private set; }
    internal Task Busy => importing ?? Task.CompletedTask;
    internal bool Reading => reading != null;
    internal bool Working => importing != null; // Until Poll has taken the result.

    // Played: the games with sessions of Sofaro itself. The import knows them too, so both count the same hours.
    internal void Read(Settings settings, IReadOnlySet<string> played)
    {
        if (reading != null || importing != null) return;
        stale = false;
        reading = Task.Run(() =>
        {
            var there = Find(appData);
            PriorData found;
            if (there != null)
            {
                var result = new LumenSource(there, PlayniteProgram.Closed).Read(default);
                if (result.Data == null) return new(new(LumenStage.Failed, Problem: result.Problem), null);
                // Entries that wait and are no longer in Playnite are asked about too. That is what they wait for.
                var listed = result.Data.Games.Select(game => game.Id).ToHashSet(StringComparer.Ordinal);
                found = result.Data with { Games = [.. result.Data.Games, .. store.LoadPrior().Waiting.Where(game => !listed.Contains(game.Id))] };
            }
            // Playnite can be gone while its hours still wait for their games.
            else if (store.LoadPrior() is { Waiting.Length: > 0 } rows) found = rows.Again;
            else return new Found(new(LumenStage.Reading), null);
            var plan = new LumenImport(store, () => { }, played.Contains).Preview(found, settings, new HashSet<PriorPair>());
            // Imported before Sofaro could take covers, or stopped in between.
            if (there != null && store.LoadPrior().Play.Length > 0)
            {
                OldSessions.Keep(folder, there);
                Owe(there, plan, found);
            }
            return new(new(LumenStage.Ready, plan, Covers: Pictures(plan, found).Select(one => one.GameId).Distinct().Count()), found, there);
        });
    }

    // Only what will really be copied.
    private IEnumerable<(string GameId, string Cover)> Pictures(PriorPlan plan, PriorData found) =>
        plan.Lines.Where(line => line.GameId != null && found.Covers.ContainsKey(line.Game.Id) && covers.Wants(line.GameId, found.Covers[line.Game.Id], facts)).OrderBy(line => line.Match).Select(line => (line.GameId!, found.Covers[line.Game.Id]));

    // The texts are taken at once, the covers later one by one.
    // Without the note the covers come from the internet. That is no reason to call the import failed.
    private void Owe(PlayniteFolder folder, PriorPlan plan, PriorData found)
    {
        try
        {
            foreach (var game in plan.Lines.Where(line => line.GameId != null && found.Texts.ContainsKey(line.Game.Id)).GroupBy(line => line.GameId!))
                facts.SetPlaynite(game.Key, found.Texts[game.OrderBy(line => line.Match).ThenBy(line => line.Game.Id, StringComparer.Ordinal).First().Game.Id]);
            var clips = folder.Clips();
            foreach (var game in plan.Lines.Where(line => line.GameId != null).GroupBy(line => line.GameId!))
            {
                var (trailer, clip) = folder.Videos(game.OrderBy(line => line.Match).Select(line => line.Game.Id), clips);
                // One that Playnite has deleted keeps no button, and neither does one that turned out to be a clip.
                if (trailer != null || facts.Trailer(game.Key) is { } old && (old == clip || !File.Exists(old))) facts.SetTrailer(game.Key, trailer);
                if (game.OrderBy(line => line.Match).Select(line => folder.Logo(line.Game.Id)).FirstOrDefault(file => file != null) is { } logo) facts.SetLogo(game.Key, logo);
                if (game.OrderBy(line => line.Match).Select(line => folder.Picture(found.Backgrounds.GetValueOrDefault(line.Game.Id))).FirstOrDefault(file => file != null) is { } art) facts.SetArt(game.Key, art);
                if (clip != null || facts.Clip(game.Key) is { } gone && !File.Exists(gone)) facts.SetClip(game.Key, clip);
            }
            facts.Save();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { GD.PushError($"Texts of Playnite: {error.Message}"); }
        try { covers.Owe(folder, Pictures(plan, found), facts); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { GD.PushError($"Covers of Playnite: {error.Message}"); }
    }

    internal void Start(SettingsStore own, PriorAnswers answers, IReadOnlySet<PriorPair> names, IReadOnlySet<string> played)
    {
        if (data is not { } found || importing != null) return;
        if (!OwedSettings.Note(own, State?.Plan, found.Settings))
        {
            Set(new(LumenStage.Ready, State?.Plan, "Sofaro cannot save its settings right now, so nothing was taken over. Close Sofaro, open it again and try once more."));
            return;
        }
        var settings = own.Current;
        var folderOf = playnite;
        importing = Task.Run(() =>
        {
            var result = new LumenImport(store, Backup, played.Contains).Run(found, settings, names, answers);
            if (result.Problem != null) return (new LumenState(LumenStage.Ready, result.Plan, result.Problem), (Settings?)null);
            if (folderOf != null)
            {
                OldSessions.Keep(folder, folderOf);
                Owe(folderOf, result.Plan, found);
            }
            // With its time, so a later import does not take away what the first one said.
            string? report = Path.Combine(folder, $"lumen-import {DateTime.Now:yyyy-MM-dd HH-mm-ss}.txt");
            try { File.WriteAllText(report, result.Report); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { report = null; }
            return (new LumenState(LumenStage.Done, result.Plan, Report: report, Covers: Pictures(result.Plan, found).Select(one => one.GameId).Distinct().Count()), result.Plan.Settings);
        });
    }

    // Once per frame while the settings are open. Taken is called once after an import that changed something.
    internal void Poll(bool searching, Settings settings, Func<IReadOnlySet<string>> played, Action<Settings?> taken)
    {
        // Games that were found meanwhile would still be missing in the preview.
        if (this.searching && !searching) stale = true;
        this.searching = searching;
        if (reading is { IsCompleted: true } read)
        {
            reading = null;
            if (read.IsFaulted) Set(new(LumenStage.Failed, Problem: $"Playnite's library cannot be read: {read.Exception!.InnerException!.Message}"));
            else if (read.Result.State.Stage == LumenStage.Reading) State = null;
            else
            {
                data = read.Result.Data;
                playnite = read.Result.Folder;
                Set(read.Result.State);
            }
        }
        if (importing is { IsCompleted: true } done)
        {
            importing = null;
            if (done.IsFaulted) Set(new(LumenStage.Ready, State?.Plan, $"Nothing was taken over. {done.Exception!.InnerException!.Message}"));
            else
            {
                Set(done.Result.State);
                if (done.Result.State.Stage == LumenStage.Done) taken(done.Result.Settings);
            }
        }
        if (stale && State?.Stage != LumenStage.Done) Read(settings, played());
        if (State != null && State.Searching != searching) Set(State);
    }

    private void Set(LumenState next) => State = next with { Searching = searching };

    // Both files as they are before the import. It throws if there is no good copy of the library.
    private void Backup()
    {
        file.CopyAside("before-lumen");
        var settings = Path.Combine(folder, "settings.json");
        if (!File.Exists(settings)) return;
        try { File.Copy(settings, Path.Combine(folder, $"settings.before-lumen-{DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture)}.json")); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw new IOException(LibraryFile.IsFull(error) ? LibraryFile.Full : "The settings could not be copied.", error);
        }
    }
}
