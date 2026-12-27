namespace Sofaro.Core;

/// <summary>Said once, after the first game in RetroArch over which the menu of Sofaro lay, and only while the menu of RetroArch opens with the same buttons.</summary>
public static class RetroArchNote
{
    public static string Text => Say.It("RetroArch's own menu came too? Set it up once: Settings, Library, Emulators");

    public static bool Is(string program) => Path.GetFileNameWithoutExtension(program).Equals("retroarch", StringComparison.OrdinalIgnoreCase);
}
