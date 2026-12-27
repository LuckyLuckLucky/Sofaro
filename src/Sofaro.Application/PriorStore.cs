using Sofaro.Core;

namespace Sofaro.Application;

// Lets the import of an earlier launcher change the library through the book, like everything else that changes it.
public sealed class PriorStore(LibraryBook book, IPriorFile file) : IPriorStore
{
    public LibrarySnapshot Load() => book.Now;
    public PriorRows LoadPrior() => file.LoadPrior();

    public void Change(Func<LibrarySnapshot, PriorRows, (LibraryChange Library, PriorRows Rows)> edit)
    {
        var rows = PriorRows.Empty;
        book.Change(now =>
        {
            (var change, rows) = edit(now, file.LoadPrior());
            // The book shows the lists too, not only the file.
            return change with { Lists = [.. change.Lists.Union(rows.Lists)] };
        }, change => file.Apply(change, rows));
    }
}
