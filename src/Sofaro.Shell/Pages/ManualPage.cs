using Godot;
using Sofaro.Core;
using Sofaro.Platform.Windows;

namespace Sofaro.Shell;

// Reading a manual. It lies over the options. Pages are drawn on a worker, one at a time: the one the player wants, then the next one and the one before.
internal sealed class ManualPage(Desk desk, ManualScreen paint) : IScreen, IDisposable
{
    private static readonly (HintKey, string)[] far = [(HintKey.Change, Say.It("Page")), (HintKey.Accept, Say.It("Larger")), (HintKey.Section, Say.It("5 pages")), (HintKey.Back, "Back")],
        near = [(HintKey.Change, Say.It("Page")), (HintKey.Accept, Say.It("Whole page")), (HintKey.Section, Say.It("5 pages")), (HintKey.Back, "Back")];
    private readonly Dictionary<int, ImageTexture> ready = [];
    private ManualBook? book;
    private Task<Work>? worker;
    private CancellationTokenSource stop = new();
    private string file = "", problem = "";
    private long last;

    // Open is set by the first work, and every other one uses it.
    private sealed record Work(PdfFile? Open, int Page, Image? Picture);
    private PdfFile? open;

    public string Trace => $"Options,Manual/{(book == null ? "opens" : $"{book.Page + 1} of {book.Pages}")}{(problem == "" ? "" : "/problem")}";
    public (HintKey Key, string Label)[]? Hints => problem != "" ? [(HintKey.Back, "Back")] : book?.Close == true ? near : far;
    public bool Covers => true;

    internal void Enter(string manual)
    {
        if (!OperatingSystem.IsWindows()) return;
        Close();
        (file, problem, last) = (manual, "", 0);
        desk.Layer = this;
        desk.Release();
        paint.Open();
        Draw(0);
    }

    public void Close()
    {
        stop.Cancel();
        stop = new();
        // The worker still needs the file for a moment. Whatever it brings is freed there.
        var (old, work) = (open, worker);
        if (work != null) work.ContinueWith(done =>
        {
            if (done.IsCompletedSuccessfully)
            {
                done.Result.Picture?.Dispose();
                if (done.Result.Open != old) Free(done.Result.Open);
            }
            Free(old);
        }, TaskScheduler.Default);
        else Free(old);
        paint.Close();
        foreach (var one in ready.Values) one.Dispose();
        ready.Clear();
        (open, worker, book) = (null, null, null);
    }

    private static void Free(PdfFile? one)
    {
        if (OperatingSystem.IsWindows()) one?.Dispose();
    }

    private void Draw(int page)
    {
        var (from, room, token, path) = (open, paint.Room, stop.Token, file);
        worker = Task.Run(() =>
        {
            if (!OperatingSystem.IsWindows()) throw new InvalidDataException("only Windows draws it");
            var pdf = from ?? new PdfFile(path);
            try
            {
                token.ThrowIfCancellationRequested();
                var picture = new Image();
                if (picture.LoadPngFromBuffer(pdf.Page(page, room.X, room.Y, token)) != Error.Ok || picture.IsEmpty())
                {
                    picture.Dispose();
                    throw new InvalidDataException("a page could not be drawn");
                }
                picture.Convert(Image.Format.Rgb8);
                picture.GenerateMipmaps();
                return new Work(pdf, page, picture);
            }
            catch when (from == null)
            {
                pdf.Dispose();
                throw;
            }
        });
    }

    public bool Input(Commands command, long at)
    {
        if (command.Back)
        {
            desk.Lift();
            desk.Release();
        }
        else if (book == null || problem != "") return true;
        else if (command.Accept) book.Zoom();
        else if (command.Change != 0) book.Turn(command.Change);
        else if (command.Page != 0) book.Turn(command.Page * ManualBook.Far);
        else if (command.Direction != 0) book.Move(command.Direction, paint.Tall);
        return true;
    }

    public void Tick()
    {
        long now = System.Environment.TickCount64;
        if (worker is { IsCompleted: true } done)
        {
            worker = null;
            if (done.IsCompletedSuccessfully)
            {
                var work = done.Result;
                open = work.Open;
                if (OperatingSystem.IsWindows()) book ??= new(work.Open!.Pages);
                ready[work.Page] = ImageTexture.CreateFromImage(work.Picture!);
                work.Picture!.Dispose();
            }
            else if (!done.IsCanceled)
            {
                GD.Print($"Manual: {done.Exception!.InnerException!.Message}"); // Without its name: it can say where the player lives.
                if (book == null || !ready.ContainsKey(book.Page)) problem = book == null ? Say.It("This file cannot be opened. It may be damaged or have a password.") : Say.It("This page cannot be shown.");
            }
        }
        if (book is { } read)
        {
            foreach (int page in ready.Keys.Where(page => Math.Abs(page - read.Page) > 1).ToArray())
                if (ready.ContainsKey(read.Page) && ready.Remove(page, out var gone)) gone.Dispose();
            if (worker == null && problem == "" && new[] { read.Page, read.Page + 1, read.Page - 1 }.Where(page => page >= 0 && page < read.Pages && !ready.ContainsKey(page)).Select(page => (int?)page).FirstOrDefault() is { } next) Draw(next);
        }
        paint.Show(book == null ? null : ready.GetValueOrDefault(book.Page), book?.Close == true, book?.Down ?? 0, book == null ? problem == "" ? Say.It("Opening…") : "" : Say.It($"Page {book.Page + 1} of {book.Pages}"),
            problem, desk.Settings.ReducedMotion, last == 0 ? 0 : (now - last) / 1000f);
        last = now;
    }

    // At the end of the program nothing runs on.
    public void Dispose()
    {
        var work = worker;
        Close();
        try { work?.Wait(2000); }
        catch (AggregateException) { }
    }
}
