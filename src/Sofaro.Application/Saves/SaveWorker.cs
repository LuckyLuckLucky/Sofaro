using System.Collections.Concurrent;

namespace Sofaro.Application.Saves;

// One thread for all work on saves, one thing after the other and below the picture and the controller.
public sealed class SaveWorker : IDisposable
{
    private readonly BlockingCollection<Action> work = [];
    private readonly Lock gate = new();
    private readonly Thread thread;
    private CancellationTokenSource stop = new();

    // Only the tests change it: a hundred of them at once leave a thread below the others no time at all, and they wait for it.
    internal const ThreadPriority Usual = ThreadPriority.BelowNormal;
    internal static ThreadPriority Priority { get; set; } = Usual;

    public SaveWorker()
    {
        thread = new(() => { foreach (var next in work.GetConsumingEnumerable()) next(); })
        { IsBackground = true, Priority = Priority, Name = "Save backups" };
        thread.Start();
    }

    // The result comes back as a task. Work that waits when a game starts is cancelled before it begins.
    public Task<T> Run<T>(Func<CancellationToken, T> job)
    {
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken token;
        lock (gate) token = stop.Token;
        work.Add(() =>
        {
            try
            {
                if (token.IsCancellationRequested) done.SetCanceled(token);
                else done.SetResult(job(token));
            }
            catch (Exception error) { done.SetException(error); }
        });
        return done.Task;
    }

    // Before a game starts. A backup that is cut off stays due, a restore that has begun to swap files is finished.
    public void Interrupt()
    {
        lock (gate)
        {
            stop.Cancel();
            stop = new();
        }
    }

    public void Dispose()
    {
        lock (gate) stop.Cancel();
        work.CompleteAdding();
        thread.Join(TimeSpan.FromSeconds(5));
    }
}
