using Sofaro.Core;

namespace Sofaro.Integrations.Emulation;

/// <summary>The look of a game in its emulator: lines of a television or the grid of a handheld, and the frame around the picture. One place to ask for all
/// emulators that can do it for a single start. What the player has set up in the emulator or written into the start options comes first.</summary>
public sealed class GameLooks(RetroArchLook retro, UserFolders user)
{
    // For the options of a game. Null: there is nothing to choose.
    public GameLook? Offers(FoundLaunch launch, InstalledEmulator[] installed, string console, (int Width, int Height)? screen) =>
        // mGBA has no page with a look for all games, so without a choice there is none.
        MgbaLook.Can(launch, installed, user) ? new(TvLook.Off, true, null) : retro.Offers(launch, installed, console, screen);

    // The start as it has to be. Look and frame: the options TvLookRule.Option and FrameOption of this game. Line: its start options.
    public FoundLaunch On(FoundLaunch launch, InstalledEmulator[] installed, string console, string? look, string? frame, string? line, (int Width, int Height)? screen)
    {
        bool Named(string argument) => line?.Contains(argument, StringComparison.Ordinal) == true;
        var wanted = TvLookRule.Read(look);
        if (wanted is not (null or TvLook.Off) && !Named("shader=")) launch = MgbaLook.On(launch, installed, user);
        if (!Named("--set-shader")) launch = retro.On(launch, installed, console, wanted);
        return Named("--appendconfig") ? launch : retro.Framed(launch, installed, console, TvLookRule.ReadFrame(frame), screen);
    }
}
