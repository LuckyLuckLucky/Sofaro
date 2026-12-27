using System.Collections.Concurrent;
using Godot;
using Sofaro.Core;

namespace Sofaro.Shell;

// "Your own keys". Lies over the settings. A key goes from the keyboard into the store of Windows and to its own service, and nowhere else.
internal sealed class KeysPage(Desk desk, KeyPage keys) : IScreen
{
    private KeysMenu? menu;
    private Task work = Task.CompletedTask; // One after the other, so the last key that was typed is the one that stays.
    private readonly ConcurrentQueue<(IReadOnlySet<string> There, KeyService? Service, KeyState State)> news = new();
    internal Action Changed = () => { };

    public string Trace => $"Settings,{menu!.View.Heading}/{menu.View.Trace}";
    public SettingsView? Rows => menu!.View;
    public (HintKey Key, string Label)[]? Hints => menu!.View.Hints;
    public bool Covers => true;
    public StageItem? Subject => new(Sofaro.Integrations.Models.ModelKind.World, "pc", "", null);

    internal void Enter()
    {
        menu = new(desk.Settings);
        desk.Layer = this;
        desk.Release();
        Do(null, null);
    }

    public void Close() => menu = null;

    // The store is asked beside the screen. A key that was typed is kept even when the page is closed before.
    private void Do(KeyService? service, Action<ISecretStore>? change)
    {
        bool online = desk.Settings.LookUpGames;
        var games = desk.Games;
        work = work.ContinueWith(async _ =>
        {
            var store = games.Secrets;
            try { change?.Invoke(store); }
            // Never the message: nobody knows what it quotes.
            catch (Exception error)
            {
                GD.PushError($"A key could not be kept: {error.GetType().Name}");
                news.Enqueue((There(store), service, KeyState.Failed));
                return;
            }
            var there = There(store);
            if (service is not { } one)
            {
                news.Enqueue((there, null, default));
                return;
            }
            if (!KeysMenu.Whole(one, there) || !online)
            {
                news.Enqueue((there, one, online ? KeyState.Half : KeyState.Offline));
                return;
            }
            news.Enqueue((there, one, KeyState.Testing));
            var state = KeyState.Silent;
            try { state = await games.CheckKey(one).ConfigureAwait(false); }
            catch (Exception error) when (error is OperationCanceledException or ObjectDisposedException or IOException) { } // Sofaro closes.
            news.Enqueue((there, one, state));
        }, TaskScheduler.Default).Unwrap();
    }

    private static IReadOnlySet<string> There(ISecretStore store) => KeysMenu.All.Select(one => one.Secret).Where(name => !string.IsNullOrWhiteSpace(store.Read(name))).ToHashSet();

    public void Tick()
    {
        while (news.TryDequeue(out var one))
        {
            menu?.Take(one.There, one.Service, one.State);
            if (one.Service != null && one.State != KeyState.Failed) Changed();
        }
    }

    public bool Input(Commands command, long at)
    {
        if (command.Direction != 0) menu!.Move(command.Direction);
        else if (command.Reset) menu!.Remove();
        else if (command.Accept)
        {
            var (order, secret, service) = menu!.Accept();
            if (order == KeyOrder.Remove) Do(service, store => store.Delete(secret));
            else if (order == KeyOrder.Type)
                keys.Ask(KeysMenu.Name(secret), "", 200, KeysMenu.Where(secret) + " " + Say.It("When it was copied, the first press puts it in."), text =>
                {
                    if (text.Trim() is { Length: > 0 } key) Do(service, store => store.Write(secret, key));
                }, () => { }, question: Say.It("Leave without saving?"), secret: true);
        }
        else if (command.Back && !menu!.Back())
        {
            desk.Lift();
            desk.Release();
        }
        return true;
    }
}
