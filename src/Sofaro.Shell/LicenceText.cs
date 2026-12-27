using System.Text;
using Godot;

namespace Sofaro.Shell;

// The notices of everything that ships with Sofaro. Godot carries its own, so they always match the engine in use.
internal static class LicenceText
{
    private static readonly (string Title, string Path)[] Files =
    [
        ("Sofaro", "res://Licences/sofaro-LICENSE.txt"),
        (".NET", "res://Licences/dotnet-LICENSE.txt"),
        ("Mona Sans", "res://Look/Fonts/MonaSans-OFL.txt"),
        ("Microsoft Edge WebView2", "res://Licences/webview2-LICENSE.txt"),
        ("rcheevos, for the numbers of game files", "res://Licences/rcheevos-LICENSE.txt"),
        ("Playnite, for how launchers and emulators are started", "res://Licences/playnite-LICENSE.txt"),
        ("AreWeAntiCheatYet, for the games with a program against cheating", "res://Licences/areweanticheatyet-LICENSE.txt"),
        ("Third-party software in .NET", "res://Licences/dotnet-NOTICES.txt")
    ];

    internal static string Build()
    {
        var text = new StringBuilder();
        Add(text, Files[0].Title, Read(Files[0].Path));
        Add(text, "Godot Engine", Engine.GetLicenseText());
        foreach (var (title, path) in Files[1..^1]) Add(text, title, Read(path));

        // The Apache text itself follows further down, because parts of Godot use it too.
        Add(text, "Game library", """
            SQLitePCLRaw
            © 2014-2024 SourceGear, LLC
            Licence: Apache-2.0

            Microsoft.Data.Sqlite
            © .NET Foundation and Contributors
            Licence: MIT, the text of .NET above

            SQLite is in the public domain.
            """);

        Add(text, "Third-party software in Godot", "");
        foreach (var component in Engine.GetCopyrightInfo())
        {
            text.Append(component["name"].AsString()).Append('\n');
            foreach (var part in component["parts"].AsGodotArray<Godot.Collections.Dictionary>())
            {
                foreach (var owner in part["copyright"].AsStringArray()) text.Append("© ").Append(owner).Append('\n');
                text.Append("Licence: ").Append(part["license"].AsString()).Append('\n');
            }
            text.Append('\n');
        }
        foreach (var (name, licence) in Engine.GetLicenseInfo()) Add(text, name.AsString(), licence.AsString());
        Add(text, Files[^1].Title, Read(Files[^1].Path));
        return text.ToString();
    }

    private static void Add(StringBuilder text, string title, string body) =>
        text.Append(title.ToUpperInvariant()).Append("\n\n").Append(body.ReplaceLineEndings("\n").Trim()).Append("\n\n\n");

    // A missing file must be seen in the text and in the log, never pass silently.
    private static string Read(string path)
    {
        var text = Godot.FileAccess.GetFileAsString(path);
        if (text != "") return text;
        GD.PushError($"Licence text missing: {path}");
        return $"The text is missing in this build: {path}";
    }
}
