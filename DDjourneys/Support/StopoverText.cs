using System.Globalization;
using DDjourneys.Core.Models;
using DDjourneys.Core.Services;
using DDjourneys.Localization;
using Location = DDjourneys.Core.Models.Location;

namespace DDjourneys.Support;

/// <summary>How the stopovers of a search are worded, the same on every page.</summary>
internal static class StopoverText
{
	/// <summary>
	/// The line under the searched connection: "via A (30 min)", and with several stopovers first of all that the
	/// journeys come from several searches. Null without stopovers.
	/// </summary>
	/// <param name="joined">The journey was put together from several searches (always so with several stopovers).</param>
	public static string? Header(JourneyQuery? query, bool joined = false)
	{
		if (query is null || ViaRouting.Normalize(query).Stopovers is not { Count: > 0 } stops) return null;

		IUiStrings strings = LocalizationService.Current.CurrentStrings;

		string via =
			string.Format(CultureInfo.CurrentCulture, strings.Plan.Via,
				string.Join(", ", stops.Select(stop => stop.Minutes > 1 ? $"{NameOf(stop.Place)} ({Length(stop.Minutes)})" : NameOf(stop.Place))));

		return stops.Count == 1 && !joined
			? via
			: $"{string.Format(CultureInfo.CurrentCulture, strings.Results.Combined, stops.Count + 1)} \u00b7 {via}";
	}

	/// <summary>"A → B → C".</summary>
	public static string Route(Location from, IEnumerable<Stopover> stops, Location to) =>
		string.Join(" \u2192 ", stops.Select(stop => stop.Place).Prepend(from).Append(to).Select(NameOf));

	/// <summary>"45 min", "2 h", "1:30 h": short enough for a chip.</summary>
	public static string Length(int minutes) =>
		minutes < 60 ? $"{minutes} min" : minutes % 60 == 0 ? $"{minutes / 60} h" : $"{minutes / 60}:{minutes % 60:00} h";

	public static string NameOf(Location place) => StopLabel.NameFor(place.Name, place.Place);
}
