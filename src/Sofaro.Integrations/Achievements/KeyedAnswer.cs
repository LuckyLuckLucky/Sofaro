using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Sofaro.Integrations.Igdb;
using Sofaro.Integrations.Lookup;

namespace Sofaro.Integrations.Achievements;

// What the services with a key have in common.
internal static class KeyedAnswer
{
    // How often anybody asks for the same thing at most.
    internal static readonly TimeSpan Every = TimeSpan.FromMinutes(10), AfterGame = TimeSpan.FromMinutes(1);

    // Tells one player from another in a file, without naming anybody.
    internal static string Player(string service, string name) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{service}|{name.ToLowerInvariant()}")))[..32];

    // Null when the text is no JSON, or none that the reader understands.
    internal static T? Read<T>(byte[] body, Func<JsonElement, T?> read) where T : class
    {
        try
        {
            using var json = JsonDocument.Parse(body);
            return read(json.RootElement);
        }
        // InvalidOperationException: a text in the JSON that is no valid Unicode.
        catch (Exception error) when (error is JsonException or InvalidOperationException) { return null; }
    }

    // Both services send some numbers as texts.
    internal static long? Whole(this JsonElement from, string name) => from.Number(name) ??
        (long.TryParse(from.Text(name), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long number) ? number : null);

    // In the past and not longer ago than that. The clock of the PC can be set back.
    internal static bool Within(DateTimeOffset? then, DateTimeOffset now, TimeSpan time) => now - then is { } age && age >= TimeSpan.Zero && age < time;
}
