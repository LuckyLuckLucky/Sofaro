namespace Sofaro.Integrations.Achievements;

// NoKey: the player gave none for the service of this game, so it is as if this did not exist.
// Unknown: no answer now and none kept. None: this game has no achievements, or no service knows this file.
// Private: Steam does not show the progress of this player. Then there may be a list, and what was earned as far as it was seen before.
public enum OnlineState { NoKey, Unknown, None, Private, Found }
