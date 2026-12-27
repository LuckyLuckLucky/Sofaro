using Godot;

namespace Sofaro.Shell;

internal static partial class Look
{
    internal const int TitleTop = 306, TitleWidth = 690, TitleIndent = -5;
    internal const float BodyLeading = 1.4f;
    internal const int MessageGap = 26, PlayGap = 38, PaddingLeft = 30, PaddingRight = 36,
        TriangleWidth = 20, TriangleHeight = 22, TriangleGap = 16, TriangleStroke = 1, ChoiceGap = 18, Outline = 2,
        PadWidth = 32, PadGap = 22, HintBottom = 60, Symbol = 17, KeyGap = 11;

    internal sealed class Fonts
    {
        internal readonly Font Regular, Strong, Heading;
        private static bool Imported(string path)
        {
            using var config = new ConfigFile();
            return config.Load(path + ".import") == Error.Ok &&
                Godot.FileAccess.FileExists(config.GetValue("remap", "path").AsString());
        }

        internal Fonts()
        {
            const string path = "res://Look/Fonts/MonaSans.ttf";
            Font? font;
            // Direct editor --path runs can see the tracked remap before its target exists.
            if (OS.HasFeature("editor") && !Imported(path) && Godot.FileAccess.FileExists(path))
                font = new FontFile { Data = Godot.FileAccess.GetFileAsBytes(path) };
            else font = GD.Load<FontFile>(path);
            if (font == null)
            {
                GD.Print("Mona Sans missing. Using Godot's fallback font.");
                Regular = Strong = Heading = ThemeDB.FallbackFont;
                return;
            }
            FontVariation Face(int weight, int width = 100) => new()
            {
                BaseFont = font,
                VariationOpentype = new Godot.Collections.Dictionary
                {
                    [0x77676874] = weight, // wght
                    [0x77647468] = width   // wdth
                }
            };
            Regular = Face(500);
            Strong = Face(600);
            Heading = Face(800, 125);
        }
    }

    // The screensaver without a picture: the screen only gets darker, so nobody has to wonder where everything is.
    internal static readonly Color IdleShade = new(0, 0, 0, .6f);
    internal static Color Faded(Color colour, float bright) => new(colour, bright);
}
