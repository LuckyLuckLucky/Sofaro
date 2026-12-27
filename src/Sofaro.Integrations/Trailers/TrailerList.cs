using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Sofaro.Integrations.Trailers;

internal sealed record TrailerSize(string Id, int Width, int Height, double Rate, int Bandwidth);

// A trailer of Steam: a video in several sizes and its sound, both in pieces of three seconds. All lists that were looked at
// have the same form. Anything else is refused, because a guess would only end in a broken video.
internal sealed partial record TrailerList(Uri Address, TrailerSize[] Sizes, string? Sound, int Pieces, double Length, string Beginning, string Media)
{
    internal const int Seconds = 3;
    private const int LargestList = 256 * 1024, MostPieces = 400;

    [GeneratedRegex(@"^video\.[a-z0-9-]+\.steamstatic\.com$", RegexOptions.CultureInvariant)] private static partial Regex Host();
    [GeneratedRegex(@"^[A-Za-z0-9_\-./]+$", RegexOptions.CultureInvariant)] private static partial Regex Plain();
    [GeneratedRegex(@"^PT(?:(\d{1,3})H)?(?:(\d{1,4})M)?(?:(\d{1,5}(?:\.\d+)?)S)?$", RegexOptions.CultureInvariant)] private static partial Regex Time();

    internal static bool IsTrusted(Uri address) => address is { IsAbsoluteUri: true, Scheme: "https", IsDefaultPort: true, UserInfo: "" } && Host().IsMatch(address.Host);

    // Null when it is not exactly what is expected.
    internal static TrailerList? Read(Uri address, byte[] data)
    {
        if (!IsTrusted(address) || data.Length > LargestList) return null;
        try
        {
            using var reader = XmlReader.Create(new MemoryStream(data), new() { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            var root = XDocument.Load(reader).Root!;
            var ns = root.Name.Namespace;
            if (root.Name.LocalName != "MPD" || (string?)root.Attribute("type") != "static" || root.Descendants(ns + "BaseURL").Any() ||
                root.Elements(ns + "Period").ToArray() is not [var period] || Duration((string?)root.Attribute("mediaPresentationDuration")) is not { } length) return null;
            int pieces = (int)Math.Ceiling(length / Seconds - 1e-6);
            if (pieces is < 1 or > MostPieces) return null;
            string? beginning = null, media = null;
            List<TrailerSize> sizes = [];
            string? sound = null;
            foreach (var set in period.Elements(ns + "AdaptationSet"))
            {
                bool video = (string?)set.Attribute("contentType") == "video";
                if (!video && ((string?)set.Attribute("contentType") != "audio" || sound != null)) continue;
                foreach (var one in set.Elements(ns + "Representation"))
                {
                    var codec = (string?)one.Attribute("codecs") ?? (string?)set.Attribute("codecs") ?? "";
                    var id = (string?)one.Attribute("id") ?? "";
                    if (!Plain().IsMatch(id) || id.Contains("..") || id.Contains('/') || (video ? !codec.StartsWith("avc1.", StringComparison.Ordinal) : codec != "mp4a.40.2" || sound != null)) continue;
                    if ((one.Element(ns + "SegmentTemplate") ?? set.Element(ns + "SegmentTemplate")) is not { } template || Number(template, "timescale") is not { } scale || scale <= 0 ||
                        Number(template, "duration") != scale * Seconds || (string?)template.Attribute("startNumber") is not (null or "1")) return null;
                    string first = (string?)template.Attribute("initialization") ?? "", next = (string?)template.Attribute("media") ?? "";
                    // The same way for everything in the list, and only beside it.
                    if (beginning != null && (first != beginning || next != media) || !IsBeside(first, false) || !IsBeside(next, true)) return null;
                    (beginning, media) = (first, next);
                    if (!video) sound = id;
                    else if (Number(one, "width") is > 0 and <= 7680 and var width && Number(one, "height") is > 0 and <= 4320 and var height && Number(one, "bandwidth") is > 0 and < int.MaxValue and var bandwidth)
                        sizes.Add(new(id, (int)width, (int)height, Rate((string?)one.Attribute("frameRate") ?? (string?)set.Attribute("frameRate")), (int)bandwidth));
                }
            }
            return sizes.Count == 0 ? null : new(address, [.. sizes.OrderBy(size => size.Height).ThenBy(size => size.Bandwidth)], sound, pieces, length, beginning!, media!);
        }
        catch (Exception error) when (error is XmlException or FormatException or OverflowException) { return null; }
    }

    // Number 0 is the beginning, which every piece needs in front of it.
    internal Uri Piece(string id, int number) => new(Address, (number == 0 ? Beginning : Media).Replace("$RepresentationID$", id)
        .Replace("$Number%05d$", number.ToString("00000", CultureInfo.InvariantCulture)));

    private static bool IsBeside(string path, bool numbered)
    {
        bool has = path.Contains("$Number%05d$");
        var rest = path.Replace("$RepresentationID$", "").Replace("$Number%05d$", "");
        return has == numbered && path.Contains("$RepresentationID$") && Plain().IsMatch(rest) && !path.Contains("..") && !path.Contains("//") && path[0] != '/';
    }

    private static long? Number(XElement from, string name) => long.TryParse((string?)from.Attribute(name), NumberStyles.None, CultureInfo.InvariantCulture, out long value) ? value : null;

    private static double? Duration(string? text)
    {
        if (text == null || Time().Match(text) is not { Success: true } parts) return null;
        double Part(int i) => parts.Groups[i] is { Success: true } g ? double.Parse(g.Value, CultureInfo.InvariantCulture) : 0;
        return Part(1) * 3600 + Part(2) * 60 + Part(3) is > 0 and var seconds ? seconds : null;
    }

    // "60/1", "30000/1001". Unknown counts as fast, so nothing too large is chosen for it.
    private static double Rate(string? text)
    {
        var parts = (text ?? "").Split('/');
        return double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double a) && a > 0
            ? parts.Length == 1 ? a : double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double b) && b > 0 ? a / b : 60 : 60;
    }
}

// Which size the next piece has. It begins with one that is there quickly and gets better as soon as the connection allows it.
// Most: how many lines the stage can show.
internal sealed class PieceChoice(TrailerSize[] sizes, int most)
{
    private const int First = 500, Fast = 720, Between = 4;
    private const double Up = 2.5, Down = 1.3;
    private readonly TrailerSize[] useful = Useful(sizes, most);
    private readonly Queue<double> speeds = new();
    private int now = -1, since;

    private static TrailerSize[] Useful(TrailerSize[] sizes, int most)
    {
        var fit = sizes.Where(size => size.Height <= (size.Rate > 31 ? Math.Min(most, Fast) : most)).ToArray();
        return fit.Length > 0 ? fit : [sizes[0]];
    }

    // The next piece is needed and not there yet.
    internal void Short()
    {
        if (now > 0) (now, since) = (now - 1, 0);
    }

    // The line is much slower than it was. False when there is nothing smaller than this height.
    internal bool Least(int height)
    {
        if (useful[0].Height >= height) return false;
        (now, since) = (0, 0);
        speeds.Clear();
        return true;
    }

    // Speed of the last piece in bits per second.
    internal void Loaded(double speed)
    {
        speeds.Enqueue(speed);
        if (speeds.Count > 3) speeds.Dequeue();
        since++;
        double usual = speeds.Average();
        if (now > 0 && usual < Down * useful[now].Bandwidth) Short();
        else if (now >= 0 && now + 1 < useful.Length && since >= (speeds.Count < 3 ? 2 : Between) && usual >= Up * useful[now + 1].Bandwidth) (now, since) = (now + 1, 0);
    }

    internal TrailerSize Next()
    {
        if (now < 0) now = Math.Max(0, Array.FindLastIndex(useful, size => size.Height <= First));
        return useful[now];
    }
}
