using System.Collections.Immutable;

namespace Sofaro.Core;

// What is played everywhere: one of the pieces that come with Sofaro, or the files of the player.
public enum Tune { Orbit, Night, Sunday, Mine }

/// <summary>The music the player has chosen for single consoles. Each one is the name of a piece of Sofaro or a file: from the music folder on, or its
/// whole path when it lies elsewhere. A part of the settings, so two with the same choices are the same.</summary>
public sealed class ConsoleMusic : IEquatable<ConsoleMusic>
{
    public static readonly ConsoleMusic None = new(ImmutableSortedDictionary<string, string>.Empty.WithComparers(StringComparer.Ordinal));
    private readonly ImmutableSortedDictionary<string, string> all;
    private ConsoleMusic(ImmutableSortedDictionary<string, string> all) => this.all = all;

    public IEnumerable<KeyValuePair<string, string>> All => all;
    public string? Of(string console) => all.GetValueOrDefault(console);

    // Null: nothing of its own any more.
    public ConsoleMusic With(string console, string? choice) => new(string.IsNullOrWhiteSpace(choice) ? all.Remove(console) : all.SetItem(console, choice));

    public bool Equals(ConsoleMusic? other) => other != null && all.SequenceEqual(other.all);
    public override bool Equals(object? other) => Equals(other as ConsoleMusic);
    public override int GetHashCode() => all.Aggregate(all.Count, (sum, one) => HashCode.Combine(sum, one.Key, one.Value));
}
