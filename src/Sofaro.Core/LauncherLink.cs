namespace Sofaro.Core;

// An argument that says to a launcher, or to Windows itself, which game to start. Nothing can be added to such a start.
public static class LauncherLink
{
    private const string Apps = @"shell:AppsFolder\";

    // A game of the Xbox app or the Microsoft Store: the family of its package and its name in there.
    public static string ToApp(string family, string app) => $"{Apps}{family}!{app}";

    public static bool Is(string argument) => argument.Contains("://", StringComparison.Ordinal) || argument.StartsWith(Apps, StringComparison.OrdinalIgnoreCase);
}
