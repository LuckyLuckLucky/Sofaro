using Sofaro.Core;

namespace Sofaro.Integrations.Emulation;

// What every console needs and whether it is there, without looking at a single game. The same rules as before a start (EmulatedStart).
public static class EmulationCheck
{
    // Games: how many each console has, by the name of the library. The order stays.
    public static ConsoleCheck[] Of(EmulationData data, InstalledEmulator[] installed, IEnumerable<(string Console, int Games)> games) =>
        [.. games.Where(one => one.Console is not (Consoles.Pc or PriorGame.Recompilation)).Select(one => data.System(one.Console) is { } system ? Of(system, installed, one.Games) with { Console = one.Console }
            : new(one.Console, one.Games, ConsoleState.Unknown, null, []))];

    // Setup: also says what Sofaro would set up in those that are there. That reads their settings.
    public static EmulatorCheck[] Emulators(EmulationData data, InstalledEmulator[] installed, EmulatorSetup? setup = null, EmulatorTools? tools = null, RetroArchLook? look = null) =>
        [.. data.Emulators.Select(info => installed.FirstOrDefault(one => one.Info.Name == info.Name) is { } found ? new EmulatorCheck(info.Name, found.Program, Sheet(found, setup, tools, look)) : new(info.Name, null, CanGet: setup != null && OperatingSystem.IsWindows() && EmulatorDownload.Offers(info.Name)))];

    private static EmulatorSheet? Sheet(InstalledEmulator emulator, EmulatorSetup? setup, EmulatorTools? tools, RetroArchLook? look)
    {
        if (setup?.Sheet(emulator) is not { } sheet || tools == null) return null;
        var cache = tools.Cache(emulator);
        return sheet with { CacheFiles = cache.Files, CacheBytes = cache.Bytes, Patches = tools.PatchFolder(emulator), Tv = Tv(emulator, look) };
    }

    private static TvLookState? Tv(InstalledEmulator emulator, RetroArchLook? look)
    {
        try { return look?.State(emulator); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    private static ConsoleCheck Of(ConsoleInfo system, InstalledEmulator[] installed, int games)
    {
        // The way that lacks the least is the one that counts, and of two equal ones the first.
        var ways = system.Start.Select(start => Way(system, start, installed.FirstOrDefault(one => one.Info.Name == start.Emulator), games)).ToArray();
        return ways.Length == 0 ? new(system.Name, games, ConsoleState.Unknown, null, []) : ways.MinBy(way => way.State)!;
    }

    private static ConsoleCheck Way(ConsoleInfo system, StartOption start, InstalledEmulator? emulator, int games)
    {
        ConsoleCheck With(ConsoleState state, Need[]? missing = null)
        {
            // Files that a setting names or the emulator installs itself have no folder to copy them to.
            bool copied = missing != null && emulator != null && (start.Core != null || missing.All(need => need.Bytes != null));
            return new(system.Name, games, state, start.Emulator, [.. (missing ?? []).Select(need => need.Name)], copied ? emulator!.BiosFolder : null, start.Core,
                missing?.SelectMany(need => need.Only ?? []).Distinct().ToArray());
        }
        if (emulator == null) return With(ConsoleState.Emulator);
        if (start.Core != null && !emulator.Cores.Contains(EmulatedStart.CoreFile(start))) return With(ConsoleState.Core);
        var lacking = (start.Needs ?? []).Where(need => emulator.Missing.Contains(need.Name)).ToArray();
        if (lacking.Length == 0) return With(ConsoleState.Ready);
        var always = lacking.Where(need => need.Only == null).ToArray();
        return always.Length > 0 ? With(ConsoleState.Files, always) : With(ConsoleState.Some, lacking);
    }
}
