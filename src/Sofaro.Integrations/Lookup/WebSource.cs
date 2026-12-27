using System.Globalization;
using System.Net;
using System.Net.Http.Headers;

namespace Sofaro.Integrations.Lookup;

// NotFound: the source answered and has nothing. Unusable: it has something nobody can use, like a file far too large.
// Later: no answer. That says nothing about the game, so it is never remembered as "nothing found".
// Denied: only for a question with a key. The key or what was made from it is not accepted (any more).
// Refused: only for a question with a key, and with one of the codes in Explains. The body says why.
internal enum WebResult { Found, NotFound, Unusable, Later, Denied, Refused }

internal sealed record WebAnswer(WebResult Result, byte[] Body)
{
    internal static readonly WebAnswer NotFound = new(WebResult.NotFound, []), Unusable = new(WebResult.Unusable, []), Denied = new(WebResult.Denied, []), Later = new(WebResult.Later, []);
}

// Pause lies between the starts of two requests, Parallel is how many run at the same time. Patience: after so many failures in a row it sleeps.
// NoneIsForbidden: the source says 403 when it has nothing, and not when it wants a break.
internal sealed record WebRules(string Name, string[] Hosts, TimeSpan Timeout, TimeSpan Pause, int Parallel, int MaxBytes, int Patience = 3, bool NoneIsForbidden = false)
{
    // Codes behind which this service explains itself, for questions with a key.
    internal int[] Explains { get; init; } = [];
}

// One service on the internet with its own limits, so a slow one holds up nobody else.
// After trouble it sleeps: until then every question is answered with Later, without a request.
internal sealed class WebSource(HttpClient http, TimeProvider clock, WebRules rules)
{
    private const int Redirects = 3;
    private static readonly TimeSpan Down = TimeSpan.FromMinutes(30), Busy = TimeSpan.FromMinutes(5),
        Shortest = TimeSpan.FromMinutes(1), Longest = TimeSpan.FromHours(1);

    private readonly SemaphoreSlim gate = new(rules.Parallel);
    private readonly Lock sync = new();
    private DateTimeOffset next, asleep;
    private long slept; // When it fell asleep, and for how long. The clock of the PC can be set back, this one cannot.
    private TimeSpan sleep;
    private int failures;
    private string? problem;

    internal string? Problem { get { lock (sync) return problem; } }
    internal bool Asleep { get { lock (sync) return Sleeps(); } }

    private bool Sleeps() => asleep - clock.GetUtcNow() is var left && left > TimeSpan.Zero && left <= Longest && clock.GetElapsedTime(slept) < sleep;

    // Only the end of the whole search throws. Everything the network can do is an answer.
    internal Task<WebAnswer> Get(Uri address, CancellationToken stop) => Send(address, null, stop);

    // Make gives a new request each time. It may carry a key: it is never written anywhere, and never follows to another address.
    internal Task<WebAnswer> Post(Uri address, Func<HttpRequestMessage> make, CancellationToken stop) => Send(address, make, stop);

    // Reads with a key, which stands in the address or in a header. For both holds the same as above.
    internal Task<WebAnswer> Keyed(Uri address, CancellationToken stop, params (string Name, string Value)[] headers) => Send(address, () =>
    {
        var request = new HttpRequestMessage(HttpMethod.Get, (Uri?)null);
        foreach (var (name, value) in headers) request.Headers.TryAddWithoutValidation(name, value);
        return request;
    }, stop);

    private async Task<WebAnswer> Send(Uri address, Func<HttpRequestMessage>? make, CancellationToken stop)
    {
        await gate.WaitAsync(stop).ConfigureAwait(false);
        try
        {
            if (Asleep) return WebAnswer.Later;
            await Pause(stop).ConfigureAwait(false);
            if (Asleep) return WebAnswer.Later;
            // Covers the whole answer. A server that sends one byte per second must not hold a place for hours.
            using var limit = new CancellationTokenSource(rules.Timeout, clock);
            using var either = CancellationTokenSource.CreateLinkedTokenSource(stop, limit.Token);
            try
            {
                return await Ask(address, make, either.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                stop.ThrowIfCancellationRequested();
                return Fail("too slow");
            }
            // The last two come from unpacking an answer that is damaged.
            catch (Exception error) when (error is HttpRequestException or IOException or InvalidDataException or InvalidOperationException)
            {
                stop.ThrowIfCancellationRequested();
                // Nobody knows what a message quotes, and the address can hold a key.
                return Fail(make == null ? error.Message : "cannot be reached");
            }
        }
        finally { gate.Release(); }
    }

    // Also for an answer that arrived and makes no sense. Three in a row and the source sleeps.
    internal WebAnswer Fail(string reason)
    {
        lock (sync)
        {
            problem = $"{rules.Name}: {reason}";
            if (++failures >= rules.Patience) Sleep(Down);
        }
        return WebAnswer.Later;
    }

    internal void Works()
    {
        // What went wrong before is over.
        lock (sync) (failures, problem) = (0, null);
    }

    private void Sleep(TimeSpan time)
    {
        failures = 0;
        var until = clock.GetUtcNow() + time;
        if (Sleeps() && until <= asleep) return;
        (asleep, slept, sleep) = (until, clock.GetTimestamp(), time);
    }

    private async Task Pause(CancellationToken stop)
    {
        TimeSpan wait;
        lock (sync)
        {
            var now = clock.GetUtcNow();
            // The clock of the PC can be set back. Then the next turn would lie far away.
            if (next < now || next > now + rules.Pause * (rules.Parallel + 1)) next = now;
            wait = next - now;
            next += rules.Pause;
        }
        if (wait > TimeSpan.Zero) await Task.Delay(wait, clock, stop).ConfigureAwait(false);
    }

    private async Task<WebAnswer> Ask(Uri address, Func<HttpRequestMessage>? make, CancellationToken stop)
    {
        for (int hop = 0; hop <= Redirects; hop++)
        {
            if (!Expected(address)) return Fail("led to an unexpected address");
            using var request = make?.Invoke() ?? new HttpRequestMessage(HttpMethod.Get, address);
            request.RequestUri = address;
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, stop).ConfigureAwait(false);
            // A client that follows redirects itself hides them. Where it ended is what counts.
            if (response.RequestMessage?.RequestUri is { } end && !Expected(end)) return Fail("led to an unexpected address");
            switch (response.StatusCode)
            {
                case HttpStatusCode.OK:
                    return await Read(response.Content, stop).ConfigureAwait(false);
                case HttpStatusCode.Unauthorized when make != null:
                    return WebAnswer.Denied;
                case var code when make != null && rules.Explains.Contains((int)code):
                    var said = await Read(response.Content, stop).ConfigureAwait(false);
                    return said.Result == WebResult.Found ? said with { Result = WebResult.Refused } : said;
                case HttpStatusCode.NotFound or HttpStatusCode.Gone:
                    return WebAnswer.NotFound;
                case HttpStatusCode.Moved or HttpStatusCode.Found or HttpStatusCode.SeeOther or
                    HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect:
                    if (make != null) return Fail("wants to lead somewhere else");
                    if (response.Headers.Location is not { } location) return Fail("led nowhere");
                    address = location.IsAbsoluteUri ? location : new Uri(address, location);
                    continue;
                case HttpStatusCode.Forbidden when rules.NoneIsForbidden:
                    return WebAnswer.NotFound;
                // GitHub says 403 when the free requests of this hour are used up.
                case HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable or HttpStatusCode.Forbidden:
                    lock (sync)
                    {
                        problem = $"{rules.Name}: asks for a break";
                        Sleep(Break(response.Headers));
                    }
                    return WebAnswer.Later;
                default:
                    return Fail($"answered {(int)response.StatusCode}");
            }
        }
        return Fail("led in circles");
    }

    private bool Expected(Uri address) => address.IsAbsoluteUri && address.Scheme == Uri.UriSchemeHttps && address.IsDefaultPort &&
        address.UserInfo.Length == 0 && rules.Hosts.Contains(address.Host, StringComparer.OrdinalIgnoreCase);

    private TimeSpan Break(HttpResponseHeaders headers)
    {
        var now = clock.GetUtcNow();
        var wanted = headers.RetryAfter?.Delta ?? headers.RetryAfter?.Date - now;
        if (wanted == null && headers.TryGetValues("X-RateLimit-Remaining", out var left) && left.FirstOrDefault() == "0" &&
            headers.TryGetValues("X-RateLimit-Reset", out var reset) &&
            long.TryParse(reset.FirstOrDefault(), NumberStyles.None, CultureInfo.InvariantCulture, out long seconds) && seconds < 253402300800)
            wanted = DateTimeOffset.FromUnixTimeSeconds(seconds) - now;
        var time = wanted ?? Busy;
        return time < Shortest ? Shortest : time > Longest ? Longest : time;
    }

    private async Task<WebAnswer> Read(HttpContent content, CancellationToken stop)
    {
        long? announced = content.Headers.ContentLength;
        if (announced > rules.MaxBytes) return WebAnswer.Unusable;
        using var stream = await content.ReadAsStreamAsync(stop).ConfigureAwait(false);
        using var body = new MemoryStream((int)(announced ?? 0));
        var part = new byte[64 * 1024];
        int count;
        while ((count = await stream.ReadAsync(part, stop).ConfigureAwait(false)) > 0)
        {
            // The length is only what the server says, so the bytes are counted too.
            if (body.Length + count > rules.MaxBytes) return WebAnswer.Unusable;
            body.Write(part, 0, count);
        }
        if (announced > body.Length) return Fail("broke off");
        return new(WebResult.Found, body.ToArray());
    }

    // The client for all sources. No cookies, no account, and a name that says nothing about the player.
    internal static HttpClient CreateClient()
    {
        var client = new HttpClient(new SocketsHttpHandler
        {
            AllowAutoRedirect = false, // Followed here, and only to known hosts.
            AutomaticDecompression = DecompressionMethods.All,
            ConnectTimeout = TimeSpan.FromSeconds(10),
            PooledConnectionLifetime = TimeSpan.FromMinutes(10),
            UseCookies = false
        }) { Timeout = Timeout.InfiniteTimeSpan }; // Every source has its own limit.
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Sofaro/1.0");
        return client;
    }
}
