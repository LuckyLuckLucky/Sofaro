using System.Text.Json;
using System.Xml;
using System.Xml.Linq;

namespace Sofaro.Integrations.Local;

// A folder that another program brings to the cloud or to another PC. Name is the program.
public sealed record SyncFolder(string Name, string Folder);

/// <summary>The folders on this PC that a sync program looks after: OneDrive, Dropbox, Google Drive, Syncthing and iCloud. After Lumen 1.5
/// (SyncFolders.cs). Only the settings of these programs are read, no account and no key.</summary>
public static class SyncFolders
{
    private const long Longest = 4 * 1024 * 1024;

    // On a worker. Home and local are folders of the user, variable reads the environment, drives gives names and roots of all drives.
    public static SyncFolder[] Find(string home, string local, Func<string, string?> variable, Func<IEnumerable<(string Label, string Root)>> drives)
    {
        List<SyncFolder> found = [];
        void Add(string name, string? folder)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(folder) || !Path.IsPathFullyQualified(folder) || !Directory.Exists(folder)) return;
                folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
                if (!found.Any(one => string.Equals(one.Folder, folder, StringComparison.OrdinalIgnoreCase))) found.Add(new(name, folder));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException) { }
        }

        Add("OneDrive", variable("OneDriveConsumer"));
        Add("OneDrive", variable("OneDrive"));
        Add("OneDrive for work", variable("OneDriveCommercial"));
        foreach (var folder in Dropbox(Path.Combine(local, "Dropbox", "info.json"))) Add("Dropbox", folder);
        Add("Dropbox", Path.Combine(home, "Dropbox"));
        try { foreach (var (label, root) in drives()) if (label.StartsWith("Google Drive", StringComparison.OrdinalIgnoreCase)) Add("Google Drive", Path.Combine(root, "My Drive")); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        Add("Google Drive", Path.Combine(home, "Google Drive"));
        foreach (var folder in Syncthing(Path.Combine(local, "Syncthing", "config.xml"))) Add("Syncthing", folder.Replace("~", home));
        Add("iCloud", Path.Combine(home, "iCloudDrive"));
        return [.. found];
    }

    // {"personal":{"path":"C:\\Users\\a\\Dropbox",…},"business":{…}}
    private static string[] Dropbox(string file)
    {
        try
        {
            if (Read(file) is not { } text) return [];
            using var json = JsonDocument.Parse(text);
            return json.RootElement.ValueKind != JsonValueKind.Object ? [] : [.. json.RootElement.EnumerateObject().Where(one => one.Value.ValueKind == JsonValueKind.Object)
                .Select(one => one.Value.TryGetProperty("path", out var path) && path.ValueKind == JsonValueKind.String ? path.GetString() : null).OfType<string>()];
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException) { return []; }
    }

    // <configuration><folder id="…" path="~/Sync">. A folder that only receives would throw our files away again.
    private static string[] Syncthing(string file)
    {
        try
        {
            if (Read(file) is not { } text) return [];
            using var reader = XmlReader.Create(new StringReader(text), new() { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            return [.. XDocument.Load(reader).Root?.Elements("folder").Where(one => (string?)one.Attribute("type") is not ("receiveonly" or "receiveencrypted"))
                .Select(one => (string?)one.Attribute("path")).OfType<string>() ?? []];
        }
        catch (XmlException) { return []; }
    }

    private static string? Read(string file)
    {
        try { return new FileInfo(file) is { Exists: true, Length: <= Longest } ? File.ReadAllText(file) : null; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
    }
}
