using System.Diagnostics;
using Sofaro.Core;
using Sofaro.Integrations.Lookup;

namespace Sofaro.Integrations.Trailers;

/// <summary>Plays a trailer of Steam piece by piece. Windows reads every piece as a small file of its own, so the next one is
/// loaded while the one before plays. The files are gone when both streams are closed.</summary>
public sealed class SteamTrailer
{
    private const int Ahead = 2;
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(8), Pause = TimeSpan.FromSeconds(1);
    private readonly TimeProvider clock;
    private readonly WebSource? web; // Null for a trailer that is kept here.
    private readonly string? kept, only; // Its folder, and the only size that is there.
    private readonly Uri address;
    private readonly string folder;
    private readonly int most;
    private readonly Func<string, bool, ITrailerReader?> open;
    private readonly Lock gate = new();
    private Task<TrailerList>? list;
    private PieceChoice? choice;
    private int streams = 2, files;
    private volatile bool damaged;

    // A kept one that lost a piece, or has one that cannot be read. A decoder that failed for a moment is no reason to delete it.
    public bool Damaged => damaged;

    // Most: how many lines the stage can show. Open reads a file: its picture or its sound.
    public SteamTrailer(HttpClient http, TimeProvider clock, string address, string profile, int most, Func<string, bool, ITrailerReader?> open)
    {
        if (!Knows(address)) throw new InvalidDataException("An unexpected address");
        this.address = new(address);
        this.clock = clock;
        // Two pieces of both streams and a beginning at once. It never sleeps by itself: a short break of the network hits all of them.
        web = new(http, clock, new("Steam trailer", [this.address.Host], Patience, TimeSpan.Zero, 5, 8 * 1024 * 1024, int.MaxValue));
        folder = Path.Combine(Root(profile), Guid.NewGuid().ToString("N"));
        (this.most, this.open) = (most, open);
    }

    // One that is kept: the same pieces from a folder.
    internal SteamTrailer(string kept, string address, string size, string profile, Func<string, bool, ITrailerReader?> open)
    {
        (this.kept, only, this.address, this.open) = (kept, size, new(address), open);
        (clock, most) = (TimeProvider.System, int.MaxValue);
        folder = Path.Combine(Root(profile), Guid.NewGuid().ToString("N"));
    }

    private SteamTrailer(SteamTrailer same)
    {
        (kept, only) = (same.kept, same.only);
        (clock, web, address, most, open, choice) = (same.clock, same.web, same.address, same.most, same.open, same.choice);
        if (same.list is { IsCompletedSuccessfully: true }) list = same.list;
        folder = Path.Combine(Path.GetDirectoryName(same.folder)!, Guid.NewGuid().ToString("N"));
    }

    // The same trailer for a jump. It keeps the list and what is known about the connection.
    public SteamTrailer Again() => new(this);

    public static bool Knows(string address) => Uri.TryCreate(address, UriKind.Absolute, out var there) && TrailerList.IsTrusted(there);

    public static HttpClient CreateClient() => WebSource.CreateClient();

    private static string Root(string profile) => Path.Combine(profile, "lookup", "trailer");

    // What a crash left behind. Only folders with names Sofaro gives itself.
    public static void Clean(string profile)
    {
        try
        {
            foreach (var old in Directory.Exists(Root(profile)) ? Directory.GetDirectories(Root(profile)) : [])
                if (Guid.TryParseExact(Path.GetFileName(old), "N", out _)) Directory.Delete(old, true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    // Both run on the thread of their stream. Stop ends every request at once.
    public ITrailerReader? Picture(double from, CancellationToken stop) => Begin(true, from, stop);
    public ITrailerReader? Sound(double from, CancellationToken stop) => Begin(false, from, stop);

    private ITrailerReader? Begin(bool video, double from, CancellationToken stop)
    {
        try
        {
            var there = List(stop);
            if (!video && there.Sound == null)
            {
                Left();
                return null;
            }
            int first = Math.Clamp((int)(from / TrailerList.Seconds), 0, there.Pieces - 1);
            return video ? new PictureStream(this, there, first, stop) : new SoundStream(this, there, first, stop);
        }
        catch
        {
            Left();
            throw;
        }
    }

    // Asked once for both streams.
    private TrailerList List(CancellationToken stop)
    {
        lock (gate) list ??= Task.Run(async () => kept != null ? Checked(() => Here(kept)) :
            TrailerList.Read(address, await Load(address, stop).ConfigureAwait(false) ?? throw new IOException("The trailer is not there any more")) ?? throw new InvalidDataException("An unknown kind of trailer"), CancellationToken.None);
        return Wait(list);
    }

    // Everything has to be there. A piece that somebody deleted would end the trailer in the middle.
    private TrailerList Here(string from)
    {
        if (TrailerList.Read(address, File.ReadAllBytes(Path.Combine(from, TrailerShelf.ListName))) is not { } all || all.Sizes.Where(size => size.Id == only).ToArray() is not [var size])
            throw new InvalidDataException("An unknown kind of trailer");
        foreach (var stream in new[] { size.Id, all.Sound }.OfType<string>())
            for (int i = 0; i <= all.Pieces; i++)
                if (!File.Exists(TrailerShelf.Piece(from, stream, i))) throw new FileNotFoundException("A piece is missing");
        return all with { Sizes = [size] };
    }

    // Number 0 is the beginning.
    private Task<byte[]?> Load(TrailerList from, string id, int number, CancellationToken stop) =>
        kept == null ? Load(from.Piece(id, number), stop) : Task.Run<byte[]?>(() => Checked(() => File.ReadAllBytes(TrailerShelf.Piece(kept, id, number))), stop);

    private T Checked<T>(Func<T> read)
    {
        try { return read(); }
        catch (Exception error) when (error is InvalidDataException or FileNotFoundException or DirectoryNotFoundException or IOException)
        {
            damaged = true;
            throw;
        }
    }

    private static T Wait<T>(Task<T> task) => task.GetAwaiter().GetResult();

    // Null: it does not exist. Behind the last piece that is the end.
    private async Task<byte[]?> Load(Uri piece, CancellationToken stop)
    {
        for (var begin = clock.GetUtcNow(); ;)
        {
            var answer = await web!.Get(piece, stop).ConfigureAwait(false);
            if (answer.Result == WebResult.Found)
            {
                web.Works();
                return answer.Body;
            }
            if (answer.Result != WebResult.Later) return null;
            if (clock.GetUtcNow() - begin >= Patience) throw new IOException(web.Problem ?? "The trailer cannot be loaded");
            await Task.Delay(Pause, clock, stop).ConfigureAwait(false);
        }
    }

    private string Write(params byte[][] parts)
    {
        Directory.CreateDirectory(folder);
        var file = Path.Combine(folder, $"{Interlocked.Increment(ref files)}.mp4");
        using var to = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        foreach (var part in parts) to.Write(part);
        return file;
    }

    private void Left()
    {
        if (Interlocked.Decrement(ref streams) > 0) return;
        try { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { } // Clean finds it at the next start.
    }

    // Pieces that are being loaded, in their order and never more than two ahead.
    private abstract class Stream<T>(SteamTrailer trailer, TrailerList list, int first, CancellationToken stop) : IDisposable
    {
        private sealed record Coming(int Piece, CancellationTokenSource Stop, Task<T?> Task);
        private const int PatienceMs = 1000, FirstMs = 3000;
        private Queue<Coming> coming = new();
        private int next = first;
        private bool taken, closed;
        protected SteamTrailer Trailer => trailer;
        protected TrailerList List => list;
        protected CancellationToken Stop => stop;
        public double Length => list.Length;

        protected abstract Task<T?> Fetch(int piece, CancellationToken stop);

        // The player wants the next piece, and it is not there yet.
        protected virtual void Short() { }

        // This piece still is not there. True when it should be loaded again in a smaller size.
        protected virtual bool Smaller(int piece) => false;

        // Default at the end of the video, and also when a piece in the middle is missing: nobody jumps over a hole.
        protected T? Take()
        {
            stop.ThrowIfCancellationRequested();
            Fill();
            if (coming.Count == 0) return default;
            if (!coming.Peek().Task.IsCompleted)
            {
                if (taken) Short();
                // What is on its way shares the line. If it got much slower, all of it would come too late.
                if (Task.WhenAny(coming.Peek().Task, Task.Delay(taken ? PatienceMs : FirstMs, stop)).GetAwaiter().GetResult() != coming.Peek().Task && !stop.IsCancellationRequested)
                    coming = new(coming.Select(one => one.Task.IsCompleted || !Smaller(one.Piece) ? one : Again(one)).ToArray());
            }
            taken = true;
            var first = coming.Dequeue();
            var piece = Wait(first.Task);
            first.Stop.Dispose();
            if (piece == null)
            {
                coming.Clear();
                next = list.Pieces;
            }
            else Fill();
            return piece;
        }

        private void Fill()
        {
            while (coming.Count < Ahead && next < list.Pieces) coming.Enqueue(Order(next++));
        }

        private Coming Order(int piece)
        {
            var own = CancellationTokenSource.CreateLinkedTokenSource(stop);
            return new(piece, own, Fetch(piece, own.Token));
        }

        private Coming Again(Coming late)
        {
            GiveUp(late);
            return Order(late.Piece);
        }

        private static void GiveUp(Coming one)
        {
            one.Stop.Cancel();
            one.Task.ContinueWith(failed => failed.Exception, TaskContinuationOptions.OnlyOnFaulted);
        }

        public virtual void Dispose()
        {
            if (closed) return;
            closed = true;
            foreach (var one in coming) GiveUp(one);
            trailer.Left();
        }

        protected static void Delete(string file)
        {
            try { File.Delete(file); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }

    private sealed class PictureStream(SteamTrailer trailer, TrailerList list, int first, CancellationToken stop)
        : Stream<Tuple<int, byte[], byte[]>>(trailer, list, first, stop), ITrailerReader
    {
        private readonly PieceChoice choice = trailer.choice ??= new(list.Sizes, trailer.most);
        private readonly Dictionary<string, Task<byte[]?>> beginnings = [];
        private ITrailerReader? now;
        private string file = "";
        private double start;
        private readonly Dictionary<int, int> heights = []; // Of every piece as it was ordered last. Two that are on their way can differ.
        private bool known;

        public int Rate => 0;
        public int Channels => 0;

        protected override Task<Tuple<int, byte[], byte[]>?> Fetch(int piece, CancellationToken stop)
        {
            TrailerSize size;
            lock (choice) size = choice.Next();
            heights[piece] = size.Height;
            if (!beginnings.TryGetValue(size.Id, out var beginning)) beginnings[size.Id] = beginning = Trailer.Load(List, size.Id, 0, Stop);
            return Get();

            async Task<Tuple<int, byte[], byte[]>?> Get()
            {
                long asked = Stopwatch.GetTimestamp();
                var data = await Trailer.Load(List, size.Id, piece + 1, stop).ConfigureAwait(false);
                double seconds = Math.Max(.001, Stopwatch.GetElapsedTime(asked).TotalSeconds);
                if (data != null) lock (choice) choice.Loaded(data.Length * 8 / seconds);
                return data == null || await beginning.ConfigureAwait(false) is not { } head ? null : Tuple.Create(piece, head, data);
            }
        }

        protected override void Short()
        {
            lock (choice) choice.Short();
        }

        protected override bool Smaller(int piece)
        {
            lock (choice) return choice.Least(heights[piece]);
        }

        public bool NextPicture(TrailerPicture into)
        {
            while (true)
            {
                if (now == null)
                {
                    if (Take() is not var (piece, head, data)) return false;
                    file = Trailer.Write(head, data);
                    now = Trailer.open(file, true) ?? throw new InvalidDataException("No picture in it");
                    (start, known) = (piece * TrailerList.Seconds, false);
                }
                if (now.NextPicture(into))
                {
                    // Some pieces count from zero, some go on.
                    if (!known) (start, known) = (into.At < TrailerList.Seconds / 2d ? start : 0, true);
                    into.At += start;
                    return true;
                }
                Next();
            }
        }

        private void Next()
        {
            now?.Dispose();
            now = null;
            if (file != "") Delete(file);
            file = "";
        }

        public bool NextSound(ref float[] data, out int length, out double at) => throw new NotSupportedException();

        public override void Dispose()
        {
            Next();
            base.Dispose();
        }
    }

    // A decoder needs what came before, or every piece begins with a click. So each one is read together with the one before it, and
    // only the values that belong to it are kept. They are counted: the times Windows gives are up to 21 ms off.
    private sealed class SoundStream(SteamTrailer trailer, TrailerList list, int first, CancellationToken stop)
        : Stream<byte[]>(trailer, list, Math.Max(0, first - 1), stop), ITrailerReader
    {
        private const int Part = 8192;
        private byte[]? head, before;
        private readonly int wanted = first;
        private int piece = Math.Max(0, first - 1), own, given;
        private float[] values = [];
        private int count;
        private double at = first * TrailerList.Seconds;

        public int Rate { get; private set; }
        public int Channels { get; private set; }

        protected override Task<byte[]?> Fetch(int number, CancellationToken stop) => Trailer.Load(List, List.Sound!, number + 1, stop);

        public bool NextSound(ref float[] data, out int length, out double time)
        {
            while (given >= count)
            {
                if (Take() is not { } now)
                {
                    (length, time) = (0, at);
                    return false;
                }
                head ??= Wait(Trailer.Load(List, List.Sound!, 0, Stop)) ?? throw new InvalidDataException("No beginning");
                int all = Decode(before == null ? [head, now] : [head, before, now]);
                int mine = all - own;
                (given, count, own, before) = (all - mine, all, mine, now);
                // The one before the first is only there to be known.
                if (piece < wanted) given = count;
                // A piece of sound begins only near a multiple of three seconds. It says itself where.
                else if (piece == wanted && Mp4.Begin(now) is { } begin && Math.Abs(begin / (double)Rate - at) < 1) at = begin / (double)Rate;
                piece++;
            }
            int step = Part / Channels * Channels;
            length = Math.Min(step, count - given);
            if (data.Length < length) data = new float[Math.Max(length, step)];
            Array.Copy(values, given, data, 0, length);
            time = at;
            given += length;
            at += length / Channels / (double)Rate;
            return true;
        }

        private int Decode(byte[][] parts)
        {
            var file = Trailer.Write(parts);
            try
            {
                using var reader = Trailer.open(file, false) ?? throw new InvalidDataException("No sound in it");
                int all = 0;
                float[] some = [];
                while (reader.NextSound(ref some, out int length, out _))
                {
                    if (values.Length < all + length) Array.Resize(ref values, Math.Max(all + length, values.Length * 2));
                    Array.Copy(some, 0, values, all, length);
                    all += length;
                }
                (Rate, Channels) = (reader.Rate, reader.Channels);
                return all;
            }
            finally { Delete(file); }
        }

        public bool NextPicture(TrailerPicture into) => throw new NotSupportedException();
    }
}
