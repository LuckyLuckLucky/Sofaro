using System.Text;
using Sofaro.Integrations.Facts;
using Sofaro.Integrations.Lookup;

namespace Sofaro.Integrations.Covers;

// Covers that are in the profile while the facts beside them are not saved yet. After a crash they would count as the player's
// own, and a wrong one would stay for good. One line per cover, written before the picture: the checksum and the game.
internal sealed class CoverNotes(string path)
{
    private readonly Lock sync = new();
    private readonly HashSet<string> open = new(StringComparer.Ordinal);

    internal void Add(string id, string mark)
    {
        lock (sync)
        {
            if (!open.Add($"{mark} {id}")) return;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                using var file = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.None);
                file.Write(Encoding.UTF8.GetBytes($"{mark} {id}\n"));
                file.Flush(true);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { } // It only matters after a crash.
        }
    }

    // What an earlier session did not get to say.
    internal void Recover(CoverFolder covers, FactsFile facts)
    {
        lock (sync)
        {
            string[] lines;
            try { lines = File.ReadAllLines(path); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return; }
            foreach (var line in lines)
            {
                if (line.IndexOf(' ') is not (> 0 and var end)) continue;
                var (mark, id) = (line[..end], line[(end + 1)..]);
                try
                {
                    if (facts.FoundCover(id) == mark || !covers.Is(id, mark)) continue;
                    facts.SetFoundCover(id, mark);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { } // The next start looks again.
                open.Add(line);
            }
            if (open.Count < lines.Length) Write();
        }
    }

    // Asked before the facts are saved, because more can come in meanwhile.
    internal string[] KnownTo(FactsFile facts)
    {
        lock (sync) return [.. open.Where(line => facts.FoundCover(line[(line.IndexOf(' ') + 1)..]) is { } mark && line.StartsWith(mark, StringComparison.Ordinal))];
    }

    internal void Done(string[] saved)
    {
        lock (sync)
        {
            if (saved.Length == 0) return;
            open.ExceptWith(saved);
            Write();
        }
    }

    // Lines that stay in the file too long do no harm.
    private void Write()
    {
        if (open.Count == 0) CacheFile.Remove(path);
        else try { CacheFile.Write(path, Encoding.UTF8.GetBytes(string.Concat(open.Select(line => line + "\n")))); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }
}
