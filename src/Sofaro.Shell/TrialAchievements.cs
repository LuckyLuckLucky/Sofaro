using Sofaro.Core;

namespace Sofaro.Shell;

// What a test run gets in the place of the keys of the player and of the internet. The real keys are never read there.

internal sealed class NoKeys : ISecretStore
{
    public string? Read(string name) => null;
    public void Write(string name, string value) { }
    public bool Delete(string name) => false;
}

// For the page of the keys in a test run. The keys of the player are never touched there.
internal sealed class TrialKeys : ISecretStore
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> all = new();
    public string? Read(string name) => all.GetValueOrDefault(name);
    public void Write(string name, string value) => all[name] = value;
    public bool Delete(string name) => all.TryRemove(name, out _);
}

// A made-up player, so a trial can put answers into its profile that count as kept.
internal sealed class ProbeKeys : ISecretStore
{
    public string? Read(string name) => name switch
    {
        SecretNames.SteamId64 => "76561190000000001",
        SecretNames.RetroAchievementsUser => "Probe",
        SecretNames.SteamApiKey or SecretNames.RetroAchievementsApiKey => "madeup",
        _ => null
    };
    public void Write(string name, string value) { }
    public bool Delete(string name) => false;
}

// Nobody should ask. If somebody does, nothing leaves this PC.
internal sealed class NoInternet : System.Net.Http.HttpMessageHandler
{
    protected override Task<System.Net.Http.HttpResponseMessage> SendAsync(System.Net.Http.HttpRequestMessage request, CancellationToken stop) =>
        throw new System.Net.Http.HttpRequestException("A test run asks nobody.");
}
