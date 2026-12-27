namespace Sofaro.Core;

// What one source says about a game. Released is "1994", "1994-11" or "1994-11-21": often only the year is known.
// Credit names where the description comes from and is always shown with it. Doubtful: the date is later than the console,
// so the text is probably about a remake.
public sealed record GameText(string Language, string? Description = null, string? Credit = null, string? Genre = null, string? Released = null, bool Doubtful = false);
