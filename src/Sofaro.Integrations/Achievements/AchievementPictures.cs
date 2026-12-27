using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Sofaro.Integrations.Covers;
using Sofaro.Integrations.Lookup;

namespace Sofaro.Integrations.Achievements;

// The small pictures of achievements, in lookup/icons of the profile. No key goes to their servers, only which picture is wanted.
internal sealed class AchievementPictures(HttpClient http, TimeProvider clock, string profile, Func<long> free)
{
    private const string Old = "/steamcommunity/public/images/apps/", New = "https://shared.akamai.steamstatic.com/community_assets/images/apps/";
    private static readonly string[] Retro = ["media.retroachievements.org"],
        Steam = ["shared.akamai.steamstatic.com", "cdn.akamai.steamstatic.com", "cdn.cloudflare.steamstatic.com", "shared.cloudflare.steamstatic.com", "steamcdn-a.akamaihd.net", "media.steampowered.com"];
    private const int AtOnce = 6;
    private readonly WebSource retro = Source(http, clock, "RetroAchievements pictures", Retro), steam = Source(http, clock, "Steam pictures", Steam);
    private readonly ConcurrentDictionary<string, bool> none = new(StringComparer.Ordinal); // Asked in this session, and they cannot be used.
    private readonly SemaphoreSlim turn = new(1);

    // They have 64 or 256 points on each side.
    private static WebSource Source(HttpClient http, TimeProvider clock, string name, string[] hosts) =>
        new(http, clock, new(name, hosts, TimeSpan.FromSeconds(10), TimeSpan.FromMilliseconds(30), AtOnce, 1024 * 1024));

    // The files that are here already, by the name that Name gives.
    internal Dictionary<string, string> Here(string key)
    {
        try { return Directory.EnumerateFiles(Folder(key)).Where(file => Path.GetExtension(file) is ".png" or ".jpg").GroupBy(file => Path.GetFileNameWithoutExtension(file)).ToDictionary(files => files.Key, files => files.First(), StringComparer.Ordinal); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return []; }
    }

    internal static string Name(string address) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(address)))[..24];

    // Loads what is missing. Arrived gets the address and the file, on any thread. First: what somebody is looking at right now. It is asked anew
    // before each picture, so the player who goes on in the list does not wait for the ones before.
    internal async Task Load(string key, IEnumerable<string> addresses, Action<string, string> arrived, CancellationToken stop, Func<IEnumerable<string>>? first = null)
    {
        await turn.WaitAsync(stop).ConfigureAwait(false);
        try
        {
            var here = Here(key);
            List<string> left = [];
            foreach (var address in addresses.Distinct(StringComparer.Ordinal))
                if (here.TryGetValue(Name(address), out var file)) arrived(address, file);
                else left.Add(address);
            await Task.WhenAll(Enumerable.Range(0, AtOnce).Select(async _ =>
            {
                while (Next() is { } address)
                    if (await One(key, address, stop).ConfigureAwait(false) is { } file) arrived(address, file);
            })).ConfigureAwait(false);

            string? Next()
            {
                var wanted = first?.Invoke() ?? [];
                lock (left)
                {
                    if ((wanted.FirstOrDefault(left.Contains) ?? left.FirstOrDefault()) is not { } next) return null;
                    left.Remove(next);
                    return next;
                }
            }
        }
        finally { turn.Release(); }
    }

    private async Task<string?> One(string key, string address, CancellationToken stop)
    {
        if (none.ContainsKey(address)) return null;
        foreach (var (source, from) in Places(address))
        {
            var answer = await source.Get(from, stop).ConfigureAwait(false);
            if (answer.Result == WebResult.Later) return null;
            if (answer.Result != WebResult.Found) continue;
            source.Works();
            switch (Picture.Check(answer.Body))
            {
                case PictureState.Cut: return null; // Next time.
                case PictureState.Bad: continue;
            }
            if (free() < Space.Least) return null;
            var file = Path.Combine(Folder(key), Name(address) + (Picture.IsPng(answer.Body) ? ".png" : ".jpg"));
            try
            {
                CacheFile.Write(file, answer.Body);
                return file;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
        }
        none.TryAdd(address, true);
        return null;
    }

    // Steam still names servers that no longer have the pictures of newer games. The same path on the new one has all of them (2026-12-23).
    // What lies anywhere else is not loaded.
    private IEnumerable<(WebSource, Uri)> Places(string address)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var there) || there.Scheme is not ("https" or "http")) yield break;
        var from = new Uri($"https://{there.Host}{there.AbsolutePath}");
        if (Retro.Contains(there.Host, StringComparer.OrdinalIgnoreCase)) yield return (retro, from);
        if (!Steam.Contains(there.Host, StringComparer.OrdinalIgnoreCase)) yield break;
        if (from.AbsolutePath.StartsWith(Old, StringComparison.Ordinal)) yield return (steam, new(New + from.AbsolutePath[Old.Length..]));
        yield return (steam, from);
    }

    private string Folder(string key) => Path.Combine(profile, "lookup", "icons", key.Replace(':', '-'));
}
