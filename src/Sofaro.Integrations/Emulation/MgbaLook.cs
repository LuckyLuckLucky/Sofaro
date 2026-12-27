using System.Text.RegularExpressions;
using Sofaro.Core;

namespace Sofaro.Integrations.Emulation;

/// <summary>Gives a game in mGBA the grid of the screen of a handheld, by its start alone: "-C shader=" counts for one start, and mGBA writes nothing of
/// it into its settings. The shader is one of those that lie beside mGBA. A shader the player has chosen there stays.</summary>
/// <remarks>Looked up in mArgumentsApply, ConfigController::parseArguments and Display::configure of mGBA 0.10.5, December 2026.</remarks>
public static partial class MgbaLook
{
    // Whether this start can have the grid.
    public static bool Can(FoundLaunch launch, InstalledEmulator[] installed, UserFolders user) => Shader(launch, installed, user) != null;

    public static FoundLaunch On(FoundLaunch launch, InstalledEmulator[] installed, UserFolders user) =>
        Shader(launch, installed, user) is { } shader ? launch with { Arguments = [.. launch.Arguments[..^1], "-C", "shader=" + shader, launch.Arguments[^1]] } : launch;

    private static string? Shader(FoundLaunch launch, InstalledEmulator[] installed, UserFolders user)
    {
        if (launch.Arguments.Length == 0 || !installed.Any(one => one.Info.Name == "mGBA" && one.Program == launch.Program)) return null;
        var own = Path.GetDirectoryName(launch.Program)!;
        var shader = Path.Combine(own, "shaders", "lcd.shader");
        try
        {
            if (!File.Exists(Path.Combine(shader, "manifest.ini"))) return null;
            // Beside the program when it is portable. Both are looked at, and one shader of the player is enough.
            foreach (var file in new[] { Path.Combine(own, "config.ini"), Path.Combine(user.Roaming, "mGBA", "config.ini") })
                if (File.Exists(file) && File.ReadLines(file).Any(line => Chosen().IsMatch(line))) return null;
            return shader;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
    }

    [GeneratedRegex(@"^\s*shader\s*=\s*\S")] private static partial Regex Chosen();
}
