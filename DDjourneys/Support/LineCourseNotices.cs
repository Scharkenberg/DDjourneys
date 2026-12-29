using DDjourneys.Core.Diagnostics;
using DDjourneys.Core.Services;

namespace DDjourneys.Support;

/// <summary>
/// The diversions of a line-course map: the active route changes of one line, fetched once per
/// map opening, as the note the map page shows beside the course. What is active for the
/// line and how the note reads is <see cref="LineDiversions"/> (Core). A route change (VVO <c>rc</c>) names no stops and
/// carries no path, so there is never a diversion to draw; the map's own stop states mark the skipped stops.
/// </summary>
public static class LineCourseNotices
{
	/// <summary>
	/// Opens the line-course map of <paramref name="courses"/> (the first sets the title) with the note of the line's
	/// active route changes: the one way every line-course opening goes (departures line rows, line search, run page).
	/// </summary>
	public static async Task OpenAsync(NetworkService network, IReadOnlyList<Core.Models.LineCourse> courses, object from)
	{
		Core.Models.LineCourse first = courses[0];

		string title = string.Format(System.Globalization.CultureInfo.CurrentCulture,
			Localization.LocalizationService.Current.CurrentStrings.Extras.LineCourseTitle, first.LineName,
			first.FirstTerminus ?? string.Empty, first.LastTerminus ?? string.Empty);

		// The map opens at once; the note joins it when it is there.
		await MapScenes.OpenAsync(MapScenes.FromLineCourses(courses), title, from, OfLineAsync(network, first.LineName));
	}

	/// <summary>
	/// The note of the line's active route changes (their titles and descriptions, one after the other), or null when the
	/// line has none or they could not be loaded.
	/// </summary>
	private static async Task<string?> OfLineAsync(NetworkService network, string? lineName)
	{
		if (string.IsNullOrWhiteSpace(lineName)) return null;

		try
		{
			Core.Models.DisruptionReport report = await network.GetDisruptionsAsync(false, CancellationToken.None);
			IReadOnlyList<Core.Models.Disruption> changes = LineDiversions.ActiveChangesOf(report.Changes, lineName, DateTimeOffset.UtcNow);

			return changes.Count == 0 ? null : string.Join("\n\n", changes.Select(LineDiversions.NoticeText));
		}
		catch (Exception ex)
		{
			DiagnosticLog.Write($"[Line course] the diversions of {lineName} failed: {ex.Message}");

			return null;
		}
	}
}
