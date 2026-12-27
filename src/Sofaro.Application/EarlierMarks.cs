using Sofaro.Core;

namespace Sofaro.Application;

/// <summary>Which marks the places had before, as long as Sofaro is open. A game that moves to another drive file by file is searched in the
/// middle, and then its place has the mark of a half-emptied folder. What it was before is the only proof of where it went. Used by one
/// search at a time.</summary>
public sealed class EarlierMarks
{
    // An update of the store changes a mark too. The last few are enough.
    private const int Most = 8;
    private readonly Dictionary<string, List<string>> all = new(StringComparer.Ordinal);

    public bool Had(string installation, string mark) => all.TryGetValue(installation, out var marks) && marks.Contains(mark);

    // What a search has changed.
    public void Note(LibrarySnapshot before, LibrarySnapshot after)
    {
        if (ReferenceEquals(before.Installations, after.Installations)) return;
        var now = after.Installations.Where(i => i.Source == LibrarySources.Local).ToDictionary(i => i.Id, i => i.Mark, StringComparer.Ordinal);
        foreach (var old in before.Installations)
        {
            if (old is not { Source: LibrarySources.Local, Mark: { } mark } || !now.TryGetValue(old.Id, out var next) || next == mark) continue;
            // Another place has taken over: then this one is over, and its marks are for nobody.
            if (next == null)
            {
                all.Remove(old.Id);
                continue;
            }
            if (!all.TryGetValue(old.Id, out var marks)) all[old.Id] = marks = [];
            marks.Remove(mark);
            marks.Add(mark);
            if (marks.Count > Most) marks.RemoveAt(0);
        }
    }
}
