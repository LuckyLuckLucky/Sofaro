namespace Sofaro.Integrations.Lookup;

// Covers never take the last room on the drive of the profile.
internal static class Space
{
    internal const long Least = 1L << 30;
    internal const string Short = "Less than 1 GB is free, so no more covers are saved.";

    // A drive that cannot be asked counts as large enough. Saving reports a full one anyway.
    internal static long Free(string folder)
    {
        try { return new DriveInfo(Path.GetPathRoot(Path.GetFullPath(folder))!).AvailableFreeSpace; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException) { return long.MaxValue; }
    }
}
