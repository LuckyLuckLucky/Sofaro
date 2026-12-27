using System.Runtime.InteropServices;

namespace Sofaro.Core;

/// <summary>A disk that sleeps needs some seconds before a program on it can start. Windows makes the one who starts it wait, and that
/// is the thread that draws. So a worker wakes the disk first, and the screen can say what it waits for.</summary>
public sealed class DiskWake(TimeProvider time, Action<Game> read)
{
    // After Longest the start goes ahead all the same: then Windows has to say what is wrong.
    public static readonly TimeSpan Longest = TimeSpan.FromSeconds(30), Unseen = TimeSpan.FromMilliseconds(150);
    private const int Short = 8; // Milliseconds. A disk that is awake answers sooner, so its games start in the same picture.
    private readonly Dictionary<string, Drive> drives = new(StringComparer.OrdinalIgnoreCase); // Used by one thread.
    private (string Game, Task Work)? waking;
    private bool wanted;
    private long since;

    /// <summary>It takes so long that the player should be told.</summary>
    public bool Slow => wanted && waking is { Work.IsCompleted: false } && time.GetElapsedTime(since) >= Unseen;

    /// <summary>Once per frame while a start is wanted. True when it can go ahead.</summary>
    public bool Ready(Game game)
    {
        if (!wanted)
        {
            (wanted, since) = (true, time.GetTimestamp());
            // Asked again after a press took the start back: the same worker still waits for the same disk.
            if (waking is not { Work.IsCompleted: false } old || old.Game != game.Id)
            {
                waking = (game.Id, Begin(game));
                waking.Value.Work.Wait(Short);
            }
        }
        return waking!.Value.Work.IsCompleted || time.GetElapsedTime(since) >= Longest;
    }

    /// <summary>No start is wanted any more.</summary>
    public void Forget() => wanted = false;

    // Each drive has one worker at a time, on a thread of its own. A drive that never answers keeps that one and no other.
    private Task Begin(Game game)
    {
        var drive = Path.GetPathRoot(game.Executable) ?? "";
        // The one before still waits. Of those that came after it only the last one is wanted.
        if (drives.TryGetValue(drive, out var busy) && busy.Offer(game)) return busy.Work;
        var worker = drives[drive] = new(game);
        return worker.Work = Task.Factory.StartNew(() =>
        {
            while (worker.Take() is { } next) Read(next);
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    private sealed class Drive(Game first)
    {
        private readonly Lock gate = new();
        private Game? next = first;
        private bool over;
        internal Task Work = Task.CompletedTask;

        // False: the worker has just gone home and takes nothing any more.
        internal bool Offer(Game game)
        {
            lock (gate)
            {
                if (!over) next = game;
                return !over;
            }
        }

        internal Game? Take()
        {
            lock (gate)
            {
                var game = next;
                next = null;
                over = game == null;
                return game;
            }
        }
    }

    // What is wrong with the file is said by the start itself.
    private void Read(Game game)
    {
        try { read(game); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { }
    }

    /// <summary>Reads a little of the program from the disk itself. That a file is there, and its beginning too, Windows can know from memory.</summary>
    public static void Touch(Game game)
    {
        const FileOptions past = (FileOptions)0x20000000; // FILE_FLAG_NO_BUFFERING. Other systems ignore it.
        const int block = 4096; // It wants whole blocks at a place in memory that is a multiple of them.
        using var file = File.OpenHandle(game.Executable, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, past);
        var room = GC.AllocateUninitializedArray<byte>(2 * block, pinned: true);
        int from = (int)((block - Marshal.UnsafeAddrOfPinnedArrayElement(room, 0) % block) % block);
        RandomAccess.Read(file, room.AsSpan(from, block), 0);
    }
}
