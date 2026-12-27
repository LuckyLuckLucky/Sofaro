namespace Sofaro.Integrations.Local;

// Whether somebody is still writing a file. Windows gives a copy its full size at once, so the size says nothing.
internal static class CopyInProgress
{
    // A file that nobody has touched for so long is opened by nobody here. A game that runs can hold its own files too.
    internal static readonly TimeSpan Fresh = TimeSpan.FromHours(2);

    internal static bool Of(FileInfo file, DateTime now)
    {
        try
        {
            // The date of the original comes last, so the day of the copy counts too. A clock that was wrong makes it fresh.
            if (now - file.LastWriteTimeUtc is var age && age >= Fresh && now - file.CreationTimeUtc is var here && here >= Fresh) return false;
            using var open = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            return false;
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException or UnauthorizedAccessException) { return false; }
        catch (IOException) { return true; }
    }
}
