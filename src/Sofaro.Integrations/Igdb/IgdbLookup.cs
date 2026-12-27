using System.Globalization;
using Sofaro.Core;
using Sofaro.Integrations.Facts;
using Sofaro.Integrations.Lookup;

namespace Sofaro.Integrations.Igdb;

// Texts, play lengths and videos of old games. The list of a console is matched here, only the hits are asked for.
// Names keeps what was found for each game, also what only comes near. Without it nobody is asked anything.
internal sealed class IgdbLookup(IgdbClient client, IgdbLists lists, FactsFile facts, TimeProvider clock, NamesFile? names = null)
{
    private const int Days = 30;
    private sealed record Hit(string GameId, int Id, string Asked, int[] Consoles);

    // PC: games whose Steam number is certain. Changed gets every game with something new. Gives how many got no answer.
    // Choice is what the player said about a game. That is above everything that is found here.
    internal async Task<(int Found, int Later)> Run(CoverQuestion[] old, FactsQuestion[] pc, Action<string> changed, Action save, CancellationToken stop, Func<string, DatabaseChoice?>? choice = null)
    {
        if (!client.HasKey) return default;
        int found = 0, later = 0;
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        List<Hit> open = [];
        foreach (var group in old.GroupBy(question => string.Join('-', IgdbConsoles.Of(question.Console) ?? [])))
        {
            stop.ThrowIfCancellationRequested();
            var consoles = IgdbConsoles.Of(group.First().Console);
            if (consoles == null) continue;
            if (await lists.Get(consoles, stop).ConfigureAwait(false) is not { } list)
            {
                later += group.Count();
                continue;
            }
            foreach (var question in group)
            {
                stop.ThrowIfCancellationRequested(); // Looking for near names takes some milliseconds for each.
                var asked = group.Key + "|" + string.Join('|', question.Names);
                Want(question.GameId, Which(question, list, asked), asked, consoles);
            }
            names?.Save();
        }
        await Steam().ConfigureAwait(false);
        foreach (var part in open.Chunk(IgdbReader.Most))
        {
            stop.ThrowIfCancellationRequested();
            if (!await Fetch(part).ConfigureAwait(false)) later += part.Length;
            save();
        }
        // Last, because the names alone are enough to answer.
        if (names != null) await Suggestions(names).ConfigureAwait(false);
        return (found, later);

        async Task Suggestions(NamesFile names)
        {
            var asked = old.Select(question => names.Of(question.GameId, DatabaseSources.Igdb)).OfType<NameFinding>()
                .Where(finding => NameRules.Decide(finding.Title, finding, choice?.Invoke(finding.GameId), today).Stand == NameStand.Ask).ToArray();
            foreach (var part in asked.SelectMany(finding => finding.Near.Append(finding.Sure)).Where(hit => hit is { Detailed: false }).Select(hit => Number(hit!.Id)).Where(id => id > 0).Distinct().Chunk(IgdbReader.Most))
            {
                if (await IgdbReader.Suggested(client, part, stop).ConfigureAwait(false) is not { } about) break; // Asked again by the next search.
                NameHit With(NameHit hit) => !hit.Detailed && Number(hit.Id) is var id && part.Contains(id)
                    ? about.TryGetValue(id, out var known) ? hit with { Year = known.Year, Maker = known.Maker, Detailed = true } : hit with { Detailed = true } : hit;
                foreach (var finding in asked)
                    names.Change(new(finding.GameId, finding.Source), now => now with { Sure = now.Sure is { } sure ? With(sure) : null, Near = [.. now.Near.Select(With)] });
            }
            names.Save();
        }

        int? Which(CoverQuestion question, IgdbList list, string asked)
        {
            var said = choice?.Invoke(question.GameId);
            NameFinding? finding = null;
            if (names != null)
            {
                var known = names.Of(question.GameId, DatabaseSources.Igdb);
                var key = FormattableString.Invariant($"{list.Asked.UtcTicks}|{asked}");
                finding = known?.Key == key ? known : Look(question, list, key, known);
                // A console can have several names. The answer of the player holds for all of them.
                var console = said?.Console is { } there && IgdbConsoles.Of(there) is { } its && its.SequenceEqual(IgdbConsoles.Of(question.Console)!) ? there : question.Console;
                if (finding.Console != console) finding = finding with { Console = console };
                if (finding != known) names.Set(finding);
            }
            else if (said == null || said.IsNone) finding = list.Find(question.Names) is { } hit ? new(question.GameId, DatabaseSources.Igdb, question.Names[0], Suggestion(hit), []) : null;
            return NameRules.Decide(question.Names[0], finding, said, today).Use is { } use && Number(use) is > 0 and var id ? id : null;
        }

        // No longer found under a new name: what was there belongs to another game.
        void Want(string id, int? hit, string asked, int[] consoles, bool number = false)
        {
            var known = facts.Igdb(id);
            if (hit is not { } now)
            {
                if (known == null) return;
                if (number && known.Asked == asked)
                {
                    // The number is still the same, so this is a gap in IGDB and no other game. Asked again in a month.
                    facts.SetIgdb(id, known with { Day = today, Rule = IgdbReader.Rule });
                    return;
                }
                facts.SetIgdb(id, null);
                changed(id);
            }
            // The date belongs to the console, and that is part of the question.
            else if (known?.Id != now || known.Asked != asked || known.Rule != IgdbReader.Rule || Math.Abs(today.DayNumber - known.Day.DayNumber) >= Days) open.Add(new(id, now, asked, consoles));
        }

        async Task Steam()
        {
            var certain = pc.Where(question => question.SteamId != null && facts.Of(question.GameId) is not { Title: not null }).ToArray();
            certain = [.. certain.Where(question => facts.Igdb(question.GameId) is not { } known || known.Rule != IgdbReader.Rule || known.Asked != $"steam|{question.SteamId}" || Math.Abs(today.DayNumber - known.Day.DayNumber) >= Days)];
            foreach (var part in certain.Chunk(IgdbReader.Most / 2)) // An answer can have more entries than numbers.
            {
                if (await IgdbReader.Steam(client, [.. part.Select(question => question.SteamId!.Value).Distinct()], stop).ConfigureAwait(false) is not { } games) later += part.Length;
                else foreach (var question in part) Want(question.GameId, games.TryGetValue(question.SteamId!.Value, out int game) ? game : null, $"steam|{question.SteamId}", [6], number: true);
            }
        }

        async Task<bool> Fetch(Hit[] hits)
        {
            int[] ids = [.. hits.Select(hit => hit.Id).Distinct()];
            if (await IgdbReader.Games(client, ids, stop).ConfigureAwait(false) is not { } games || await IgdbReader.Lengths(client, ids, stop).ConfigureAwait(false) is not { } lengths) return false;
            int[] originals = [.. ids.Where(id => !lengths.ContainsKey(id) && games.ContainsKey(id)).Select(id => IgdbReader.Original(games[id])).OfType<int>().Where(id => !lengths.ContainsKey(id)).Distinct()];
            if (originals.Length > 0)
            {
                if (await IgdbReader.Lengths(client, originals, stop).ConfigureAwait(false) is not { } more) return false;
                foreach (var (id, length) in more) lengths.TryAdd(id, length);
            }
            foreach (var hit in hits)
            {
                bool here = games.TryGetValue(hit.Id, out var game);
                names?.Change(new(hit.GameId, DatabaseSources.Igdb), finding => Gone(finding, $"{hit.Id}", here ? null : today));
                if (!here)
                {
                    // IGDB has taken it away. What is known stays, and it is asked again in a month.
                    var known = facts.Igdb(hit.GameId);
                    facts.SetIgdb(hit.GameId, known?.Id == hit.Id ? known with { Asked = hit.Asked, Day = today, Rule = IgdbReader.Rule } : new(hit.Id, hit.Asked, today, new("english")) { Rule = IgdbReader.Rule });
                    continue;
                }
                if (!lengths.TryGetValue(hit.Id, out var length) && IgdbReader.Original(game) is { } original) lengths.TryGetValue(original, out length);
                var next = IgdbReader.Read(game, hit.Consoles, hit.Asked, today, length);
                facts.SetIgdb(hit.GameId, facts.Igdb(hit.GameId) is { Refused: { } day } old && old.Video == next.Video ? next with { Refused = day } : next);
                found++;
                changed(hit.GameId);
            }
            return true;
        }
    }

    // What the player types instead of the name of the game, in the list of its console. The best one first. Null: there is no list.
    // Online: a missing or old list may be loaded, and year and maker are asked for, because two games can have the same name.
    internal async Task<NameHit[]?> Typed(string console, string text, bool online, CancellationToken stop)
    {
        if (IgdbConsoles.Of(console) is not { } consoles || await lists.Get(consoles, stop, online).ConfigureAwait(false) is not { } list) return null;
        if (string.IsNullOrWhiteSpace(text)) return [];
        var answer = list.Look([text]);
        NameHit[] hits = [.. (answer.Hit is { } hit ? answer.Near.Prepend(hit) : answer.Near).Select(Suggestion)];
        if (!online || hits.Length == 0 || await IgdbReader.Suggested(client, [.. hits.Take(IgdbReader.Most).Select(one => Number(one.Id))], stop).ConfigureAwait(false) is not { } about) return hits;
        return [.. hits.Select(one => about.TryGetValue(Number(one.Id), out var known) ? one with { Year = known.Year, Maker = known.Maker, Detailed = true } : one)];
    }

    private static NameFinding Look(CoverQuestion question, IgdbList list, string key, NameFinding? known)
    {
        var answer = list.Look(question.Names);
        var before = known == null ? [] : known.Near.Concat(new[] { known.Sure }.OfType<NameHit>()).DistinctBy(hit => hit.Id).ToDictionary(hit => hit.Id);
        // Year and maker of the last time still hold.
        NameHit Known(IgdbGame game) => Suggestion(game) is var hit && before.TryGetValue(hit.Id, out var old) ? old with { Name = hit.Name } : hit;
        return new(question.GameId, DatabaseSources.Igdb, question.Names[0], answer.Hit is { } sure ? Known(sure) : null, [.. answer.Near.Select(Known)], answer.Several)
        {
            Key = key, Told = known?.Told == true, GoneId = known?.GoneId, GoneSince = known?.GoneSince
        };
    }

    private static NameFinding Gone(NameFinding finding, string id, DateOnly? day) => day == null
        ? finding.GoneId == id ? finding with { GoneId = null, GoneSince = null } : finding
        : finding.GoneId == id ? finding : finding with { GoneId = id, GoneSince = day };

    private static int Number(string id) => int.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out int number) ? number : 0;
    private static NameHit Suggestion(IgdbGame game) => new($"{game.Id}", game.Name);
}
