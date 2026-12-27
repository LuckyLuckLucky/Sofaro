using System.Globalization;
using Sofaro.Core;

namespace Sofaro.Integrations.Recomps;

// The row "Needs the game file" in the options of a port, before and after somebody looked. Sofaro never says where to get such a file.
public static class RomTexts
{
    public static OwnRow Before(RomNeed need) =>
        new("Needs the game file", need.Title, $"The port asks for a file of the original game for {need.Console}. Sofaro can look whether one of your own files is the right one. It only reads them.", "Look for it");

    public static OwnRow Looking(RomNeed need) => new("Needs the game file", "Looking…", $"{need.Title}, for {need.Console}.", null);

    // Looked: how many files there were. Away: how many lie on a drive that is not connected.
    public static OwnRow After(RomNeed need, RomAnswer answer, int looked, int away = 0)
    {
        var (value, help) = answer.Found.FirstOrDefault() switch
        {
            { Inside: { } inside } one => (one.Fit == RomFit.OtherVersion ? "Another version" : "In an archive", $"\"{inside}\" lies in {one.File}. {Fits(one, need)}{(one.Fit == RomFit.OtherVersion ? "" : " Unpack it first, the port wants the file itself.")}"),
            { } one => (one.Fit == RomFit.OtherVersion ? "Another version" : "Found", $"{one.File}. {Fits(one, need)}"),
            _ => ("Not found", looked == 0 ? away > 0 ? $"The port needs {need.Title}." : $"There are no games for {need.Console} in your library. The port needs {need.Title}."
                : looked == 1 ? $"Your only file for {need.Console} is not the right one. The port needs {need.Title}."
                : $"None of your {looked.ToString("N0", CultureInfo.InvariantCulture)} files for {need.Console} is the right one. The port needs {need.Title}.")
        };
        if (answer.NotChecked.Length > 0 && answer.Found.All(one => one.Fit == RomFit.OtherVersion))
            help += answer.NotChecked.Length == 1 ? $" {Path.GetFileName(answer.NotChecked[0])} could not be looked into." : $" {answer.NotChecked.Length} files could not be looked into, for example {Path.GetFileName(answer.NotChecked[0])}.";
        if (away > 0 && answer.Found.All(one => one.Fit == RomFit.OtherVersion)) help += $" {(away == 1 ? "1 more file lies" : $"{away.ToString("N0", CultureInfo.InvariantCulture)} more files lie")} on a drive that is not connected.";
        return new("Needs the game file", value, help, "Look again");
    }

    private static string Fits(RomFound one, RomNeed need) => one.Fit switch
    {
        RomFit.Exact => "This is the file the port needs.",
        RomFit.OtherOrder => $"This is the right game, but its bytes stand in another order ({(one.Order == RomOrder.V64 ? ".v64" : ".n64")}). Some ports take only .z64.",
        _ => $"This is the right game in another version. The port needs {need.Title}."
    };
}
