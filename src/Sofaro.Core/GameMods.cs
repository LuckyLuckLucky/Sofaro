namespace Sofaro.Core;

public enum ModLoader { BepInEx, MelonLoader, Smapi }

// Why Sofaro does not move a mod. Twice: it lies there switched on and off at the same time. InTheWay: a file of the same name lies where one of it has to
// go. TooMany: more files than Sofaro looks at. Unreadable: one of its folders cannot be read.
public enum ModTrouble { None, Twice, InTheWay, TooMany, Unreadable }

// One mod of a game. Key stays the same whether it is on or off. Ids and Needs are the names that mods call each other by, as far as they say them.
public sealed record GameMod(string Key, string Name, ModLoader Loader, bool On, string? Version = null, ModTrouble Trouble = ModTrouble.None)
{
    public string[] Ids { get; init; } = [];
    public string[] Needs { get; init; } = [];
    public bool Stays => Trouble != ModTrouble.None;
}

// A set of the player: which mods are on in it. All others are off.
public sealed record ModSet(string Name, string[] On);

public static class ModRules
{
    // Mods that are on and want one that would be off. Names, each once.
    public static string[] NeededBy(GameMod mod, IEnumerable<GameMod> all) =>
        [.. all.Where(one => one.On && one.Key != mod.Key && one.Needs.Intersect(mod.Ids, StringComparer.OrdinalIgnoreCase).Any()).Select(one => one.Name).Distinct()];

    // What this one wants and is there, but switched off.
    public static string[] Lacks(GameMod mod, IReadOnlyCollection<GameMod> all) =>
        [.. all.Where(one => !one.On && one.Key != mod.Key && mod.Needs.Intersect(one.Ids, StringComparer.OrdinalIgnoreCase).Any()).Select(one => one.Name).Distinct()];

    public static bool Wants(ModSet set, GameMod mod) => set.On.Contains(mod.Key, StringComparer.OrdinalIgnoreCase);

    // Whether the mods are exactly as in the set. One of the set that is not there any more does not count.
    public static bool Is(ModSet set, IReadOnlyCollection<GameMod> all) => all.All(mod => mod.On == Wants(set, mod));

    // What Sofaro would switch for it, and the names of those that would have to be switched too and stay as they are.
    public static int Changes(ModSet set, IEnumerable<GameMod> all) => all.Count(mod => !mod.Stays && mod.On != Wants(set, mod));
    public static string[] Staying(ModSet set, IEnumerable<GameMod> all) => [.. all.Where(mod => mod.Stays && mod.On != Wants(set, mod)).Select(mod => mod.Name)];
}
