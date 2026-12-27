using System.Text.Json;
using Sofaro.Integrations.Local;

namespace Sofaro.Integrations.Stores;

// "goggame-<id>.info", which GOG puts into the folder of a game: its name and how it is started. Each extra has one of its own beside it.
// Program is null when the file names none that is there. Starts: it names one, also when that is missing right now.
internal sealed record GogInfo(string? Id, string? Name, string? Program, string[] Arguments, bool Extra, bool Starts)
{
    private const long Longest = 4 << 20;

    // Null when it cannot be read. That says nothing about the game.
    internal static GogInfo? Read(string folder, string file) => Read(folder, file, out _);

    // Held: another program has it right now, so a moment later it can say something.
    internal static GogInfo? Read(string folder, string file, out bool held)
    {
        held = false;
        try
        {
            if (new FileInfo(file).Length > Longest) return null;
            using var document = JsonDocument.Parse(File.ReadAllBytes(file));
            var info = document.RootElement;
            if (info.ValueKind != JsonValueKind.Object) return null;
            var (id, root) = (Text(info, "gameId"), Text(info, "rootGameId"));
            // Some extras bring a way to start as well. They still belong to another game.
            bool extra = id != null && root != null && id != root;
            JsonElement[] tasks = info.TryGetProperty("playTasks", out var list) && list.ValueKind == JsonValueKind.Array ? [.. list.EnumerateArray().Where(task => task.ValueKind == JsonValueKind.Object)] : [];
            bool starts = false;
            foreach (var task in tasks)
            {
                // The other kind leads to a page on the internet.
                if (!task.TryGetProperty("isPrimary", out var primary) || primary.ValueKind != JsonValueKind.True || Text(task, "type") is { } type && type != "FileTask") continue;
                starts = true;
                if (GameProgram.Inside(folder, Text(task, "path")) is { } program) return new(id, Text(info, "name"), program, GameProgram.Arguments(Text(task, "arguments") ?? ""), extra, true);
            }
            return new(id, Text(info, "name"), null, [], extra, starts);
        }
        catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            held = error is IOException and not (FileNotFoundException or DirectoryNotFoundException);
            return null;
        }
    }

    private static string? Text(JsonElement from, string name) => from.TryGetProperty(name, out var value) ? value.ValueKind switch
    {
        JsonValueKind.String when !string.IsNullOrWhiteSpace(value.GetString()) => value.GetString()!.Trim(),
        JsonValueKind.Number => value.GetRawText(),
        _ => null
    } : null;
}
