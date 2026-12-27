using System.Buffers.Binary;
using Sofaro.Core;

namespace Sofaro.Shell;

internal static class CoverWorker
{
    // The covers that are there for a game, the one to show first. Ids: the game itself, then all that were joined into it. A joined
    // game keeps its cover under its own id, so nothing has to be moved for a join or to undo one.
    internal static IEnumerable<(string Id, string Path)> Files(string profile, IEnumerable<string> ids) => ids
        .SelectMany(id => new[] { ".png", ".jpg" }.Select(end => (Id: id, Path: Path.Combine(profile, "covers", CoverPalette.FileStem(id) + end))))
        // Last those that were loaded because there is no other, see MoreCovers.
        .Concat(ids.SelectMany(id => new[] { ".png", ".jpg" }.Select(end => (Id: id, Path: Path.Combine(profile, Integrations.Facts.MoreCovers.Folder, CoverPalette.FileStem(id) + end)))))
        .Where(file => File.Exists(file.Path));

    // Bound allocations before passing compressed data to the native decoder.
    internal static void CheckSize(ReadOnlySpan<byte> data, bool png)
    {
        static void Validate(uint width, uint height)
        {
            if (width is 0 or > 6000 || height is 0 or > 6000 || width * height > 24000000)
                throw new InvalidDataException("invalid or oversized cover");
        }

        if (png && data.Length >= 24 && data[12..16].SequenceEqual("IHDR"u8))
        {
            Validate(BinaryPrimitives.ReadUInt32BigEndian(data[16..]), BinaryPrimitives.ReadUInt32BigEndian(data[20..]));
            return;
        }
        if (!png && data.StartsWith((ReadOnlySpan<byte>)[0xff, 0xd8]))
        {
            data = data[2..];
            while (data.Length >= 4 && data[0] == 0xff)
            {
                data = data[1..];
                if (data[0] == 0xff) continue;
                int length = BinaryPrimitives.ReadUInt16BigEndian(data[1..]);
                if (length < 2 || length >= data.Length) break;
                if (data[0] is >= 0xc0 and <= 0xc3 && length >= 8)
                {
                    Validate(BinaryPrimitives.ReadUInt16BigEndian(data[6..]), BinaryPrimitives.ReadUInt16BigEndian(data[4..]));
                    return;
                }
                data = data[(length + 1)..];
            }
        }
        throw new InvalidDataException("invalid image header");
    }

    // Poll calls this only after completion. Shutdown also waits for an in-flight decode.
    internal static T? Take<T>(ref Task<T?>? worker, Action<string> log) where T : struct
    {
        var task = worker;
        worker = null;
        if (task is null) return null;
        try
        {
            return task.GetAwaiter().GetResult();
        }
        catch (Exception error)
        {
            log($"Cover decode failed: {error.Message.ReplaceLineEndings(" ")}");
            return null;
        }
    }
}
