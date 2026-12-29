using DDjourneys.Core.Models;

namespace DDjourneys.Core.Services;

/// <summary>The filter of a fetched board: the lines somebody chose, and whether cancelled departures are shown.</summary>
public static class BoardFilter
{
	/// <summary>One key per line: names that differ only in spaces or case are the same line ("S 1", "s1").</summary>
	public static string LineKey(string? name) =>
		name is null ? string.Empty
		: (name.Any(char.IsWhiteSpace) ? string.Concat(name.Where(character => !char.IsWhiteSpace(character))) : name).ToUpperInvariant();

	/// <summary>
	/// Keeps the departures of <paramref name="lines"/> (all of them when none is picked, matched by
	/// <see cref="LineKey"/>) and drops cancelled ones unless <paramref name="showCancelled"/> asks for them.
	/// </summary>
	public static IReadOnlyList<Departure> Apply(IReadOnlyList<Departure> board,
		IReadOnlyCollection<string>? lines, bool showCancelled)
	{
		HashSet<string>? picked = lines is { Count: > 0 } ? [.. lines.Select(LineKey)] : null;

		if (picked is null && showCancelled) return board;

		return
			(List<Departure>)
			[.. board.Where(departure =>
				(picked is null || picked.Contains(LineKey(departure.Line.Name)))
				&& (showCancelled || !departure.IsCancelled))];
	}
}
