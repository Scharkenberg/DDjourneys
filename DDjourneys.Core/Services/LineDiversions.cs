using DDjourneys.Core.Models;

namespace DDjourneys.Core.Services;

/// <summary>
/// Diversions on the line-course maps. A route change (VVO <c>rc</c>) names no stops and has no geometry, so a diversion
/// path cannot be drawn; the map marks the stops the run itself says are cancelled and shows the notice.
/// </summary>
public static class LineDiversions
{
	/// <summary>The route changes of the line in force at <paramref name="now"/>.</summary>
	public static IReadOnlyList<Disruption> ActiveChangesOf(IReadOnlyList<Disruption> changes,
		string? lineName, DateTimeOffset now) =>
		[.. changes.Where(change => change.IsActiveAt(now) && LineDisruptions.AffectsLine(change, lineName))];

	/// <summary>
	/// The text of one change for the notice card: the title as its own paragraph, then the description.
	/// </summary>
	public static string NoticeText(Disruption change)
	{
		return string.IsNullOrWhiteSpace(change.Description)
			? change.Title
			: $"{change.Title}\n\n{change.Description}";
	}
}
