using System.Buffers.Binary;
using System.IO.Pipes;
using System.Text.Json;

namespace Sofaro.Integrations.Local;

// What Discord shows: the game, the console it is played on, and since when.
public sealed record DiscordGame(string Title, string Console, DateTimeOffset Since);

/// <summary>Tells the Discord on this PC which game runs, over the pipe that Discord offers for it. After Lumen 1.5 (SystemTweaks.cs). Discord itself shows
/// it to the friends of the player, so it is off until the player wants it. No account, no password and no message are touched. Everything happens on one
/// worker, and a Discord that is closed or does not answer costs nothing.</summary>
public sealed class DiscordStatus : IDisposable
{
    private const int Pipes = 10, Longest = 64 * 1024;
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(3);

    private readonly string application;
    private readonly Func<int, CancellationToken, Task<Stream?>> open;
    private readonly TimeSpan again;
    private readonly CancellationTokenSource stop = new();
    private readonly SemaphoreSlim news = new(0);
    private readonly Task worker;
    private volatile DiscordGame? wanted;

    // Application is the id that Discord gives to a program. It is public and no key.
    public DiscordStatus(string application) : this(application, TimeSpan.FromSeconds(30), Pipe) { }

    // Again: how long after a failure it is tried once more, while the game runs.
    internal DiscordStatus(string application, TimeSpan again, Func<int, CancellationToken, Task<Stream?>> open)
    {
        (this.application, this.again, this.open) = (application, again, open);
        worker = Task.Run(Run);
    }

    // Null: no game. Can be said in every picture.
    public void Show(DiscordGame? game)
    {
        if (wanted == game) return;
        wanted = game;
        news.Release();
    }

    private async Task Run()
    {
        Stream? pipe = null;
        DiscordGame? shown = null;
        try
        {
            while (true)
            {
                // Discord can be started while the game runs.
                await news.WaitAsync(shown == wanted ? Timeout.InfiniteTimeSpan : again, stop.Token).ConfigureAwait(false);
                var game = wanted;
                if (game == shown) continue;
                try
                {
                    // Nothing was shown, so there is nothing to take back either.
                    if (pipe == null && game == null) { shown = null; continue; }
                    using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
                    limit.CancelAfter(Patience);
                    pipe ??= await Connect(limit.Token).ConfigureAwait(false);
                    if (pipe == null) continue;
                    await Send(pipe, 1, Activity(game), limit.Token).ConfigureAwait(false);
                    shown = game;
                    if (game != null) continue;
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or TimeoutException or InvalidDataException or ObjectDisposedException || error is OperationCanceledException && !stop.IsCancellationRequested) { shown = null; }
                // Closed after a game: Discord takes the status away with it.
                if (pipe != null) await pipe.DisposeAsync().ConfigureAwait(false);
                pipe = null;
            }
        }
        catch (OperationCanceledException) { }
        finally { if (pipe != null) await pipe.DisposeAsync().ConfigureAwait(false); }
    }

    private async Task<Stream?> Connect(CancellationToken token)
    {
        for (int i = 0; i < Pipes; i++)
        {
            if (await open(i, token).ConfigureAwait(false) is not { } pipe) continue;
            try
            {
                await Send(pipe, 0, JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, object> { ["v"] = 1, ["client_id"] = application }), token).ConfigureAwait(false);
                return pipe;
            }
            catch
            {
                await pipe.DisposeAsync().ConfigureAwait(false);
                throw;
            }
        }
        return null;
    }

    internal static byte[] Activity(DiscordGame? game)
    {
        Dictionary<string, object> args = new() { ["pid"] = Environment.ProcessId };
        if (game != null)
            args["activity"] = new Dictionary<string, object>
            {
                // Discord refuses texts below two signs and above 128.
                ["details"] = Fitting(game.Title), ["state"] = Fitting(game.Console), ["status_display_type"] = 2, // "Playing" and the name of the game, not that of Sofaro.
                ["timestamps"] = new Dictionary<string, object> { ["start"] = game.Since.ToUnixTimeSeconds() }
            };
        return JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, object> { ["cmd"] = "SET_ACTIVITY", ["nonce"] = Guid.NewGuid().ToString(), ["args"] = args });
    }

    private static string Fitting(string text) => text.Length switch { < 2 => text.PadRight(2, '\u200b'), > 128 => text[..(char.IsHighSurrogate(text[126]) ? 126 : 127)] + "…", _ => text };

    // Four bytes for the kind, four for the length, then the text. Every one is answered in the same way.
    private static async Task Send(Stream pipe, int kind, byte[] text, CancellationToken token)
    {
        var data = new byte[8 + text.Length];
        BinaryPrimitives.WriteInt32LittleEndian(data, kind);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(4), text.Length);
        text.CopyTo(data, 8);
        await pipe.WriteAsync(data, token).ConfigureAwait(false);
        await pipe.FlushAsync(token).ConfigureAwait(false);
        await pipe.ReadExactlyAsync(data.AsMemory(0, 8), token).ConfigureAwait(false);
        int answer = BinaryPrimitives.ReadInt32LittleEndian(data), length = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(4));
        if (length is < 0 or > Longest) throw new InvalidDataException("Discord sent something else.");
        await pipe.ReadExactlyAsync(new byte[length], token).ConfigureAwait(false);
        if (answer == 2) throw new InvalidDataException("Discord does not accept this."); // For example an unknown application.
    }

    private static async Task<Stream?> Pipe(int number, CancellationToken token)
    {
        var name = "discord-ipc-" + number;
        // Asking for one that is not there would wait for it.
        if (!OperatingSystem.IsWindows() || !File.Exists(@"\\.\pipe\" + name)) return null;
        var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        try
        {
            await pipe.ConnectAsync(300, token).ConfigureAwait(false);
            return pipe;
        }
        catch (Exception error) when (error is TimeoutException or IOException or UnauthorizedAccessException)
        {
            await pipe.DisposeAsync().ConfigureAwait(false);
            return null;
        }
    }

    public void Dispose()
    {
        stop.Cancel();
        try { worker.Wait(1000); }
        catch (AggregateException) { }
    }
}
