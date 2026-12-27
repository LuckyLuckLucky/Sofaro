using System.Buffers.Binary;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Sofaro.Integrations.Emulation;

// A game that is a whole folder, as on the PlayStation 3 and later or the Wii U. Such games bring their own title.
internal sealed partial record FolderGame(string File, string? Title, string? Id)
{
    private const long Longest = 1024 * 1024;

    // Null when it is no folder. Throws IO errors.
    internal static FolderGame? Of(string sourceKey, string[] patterns) => Place(sourceKey, patterns) is { } folder ? Read(folder, patterns) : null;

    // Where a game of the library lies that is a folder: the folder itself, or the one that was unpacked out of its archive. The start, the saves and the trophies all ask here.
    internal static string? Place(string sourceKey, string[] patterns)
    {
        if (Directory.Exists(sourceKey)) return sourceKey;
        var file = UnpackedGames.File(sourceKey);
        if (file == sourceKey) return null;
        // The outermost folder that leads to this file: its name can be the title id.
        var place = Path.GetFullPath(UnpackedGames.PlaceOf(sourceKey));
        string? game = null;
        for (var folder = Path.GetDirectoryName(file); folder != null && (folder.Equals(place, StringComparison.OrdinalIgnoreCase) || folder.StartsWith(place + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)); folder = Path.GetDirectoryName(folder))
            if (Read(folder, patterns) is { } found && Path.GetFullPath(found.File).Equals(file, StringComparison.OrdinalIgnoreCase)) game = folder;
        return game;
    }

    // Null when the folder is no game. Throws IO errors.
    internal static FolderGame? Read(string folder, string[] patterns)
    {
        foreach (var pattern in patterns)
        {
            var place = Path.Combine(folder, Path.GetDirectoryName(pattern) ?? "");
            if (!Directory.Exists(place)) continue;
            var file = Directory.GetFiles(place, Path.GetFileName(pattern)).Order(StringComparer.OrdinalIgnoreCase).FirstOrDefault();
            if (file == null) continue;
            if (EmulationData.Extension(file) == "rpx") return new(file, WiiU(Path.Combine(folder, "meta", "meta.xml")), null);
            var values = PlayStation(Path.Combine(Path.GetDirectoryName(place)!, "PARAM.SFO")) ?? PlayStation(Path.Combine(place, "sce_sys", "param.sfo"));
            // Data and updates of a PlayStation 3 game lie in folders like the game itself.
            if (values?.GetValueOrDefault("CATEGORY") is "GD" or "2D" or "PP") return null;
            return new(file, Plain(values?.GetValueOrDefault("TITLE")), values?.GetValueOrDefault("TITLE_ID") ?? EmulatedStart.IdOf(folder));
        }
        return null;
    }

    // PARAM.SFO: a header with the places of names and values, then one entry of 16 bytes per value. All numbers little endian.
    private static Dictionary<string, string>? PlayStation(string file)
    {
        try
        {
            if (!System.IO.File.Exists(file) || new FileInfo(file).Length > Longest) return null;
            var data = System.IO.File.ReadAllBytes(file).AsSpan();
            if (!data.StartsWith("\0PSF"u8)) return null;
            var values = new Dictionary<string, string>(StringComparer.Ordinal);
            int names = Number(data, 8), texts = Number(data, 12);
            for (int entry = 20, left = Number(data, 16); left > 0; left--, entry += 16)
            {
                if (BinaryPrimitives.ReadUInt16LittleEndian(data[(entry + 2)..]) == 0x0404) continue; // A number
                var name = Text(data[(names + BinaryPrimitives.ReadUInt16LittleEndian(data[entry..]))..]);
                values[name] = Text(data.Slice(texts + Number(data, entry + 12), Number(data, entry + 4)));
            }
            return values;
        }
        // A damaged file only means that the folder names the game.
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentOutOfRangeException or IndexOutOfRangeException or OverflowException) { return null; }

        static int Number(ReadOnlySpan<byte> data, int at) => checked((int)BinaryPrimitives.ReadUInt32LittleEndian(data[at..]));
        static string Text(ReadOnlySpan<byte> data) => Encoding.UTF8.GetString(data.IndexOf((byte)0) is >= 0 and var end ? data[..end] : data);
    }

    private static string? WiiU(string file)
    {
        try
        {
            return System.IO.File.Exists(file) && new FileInfo(file).Length <= Longest ? Plain(XDocument.Load(file).Root?.Element("longname_en")?.Value) : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or XmlException) { return null; }
    }

    private static string? Plain(string? title) => title != null && Marks().Replace(title, " ").Trim() is { Length: > 0 } plain ? EmulatedTitle.Clean(plain) : null;

    [GeneratedRegex(@"[™®©\s]+")] private static partial Regex Marks();
}
