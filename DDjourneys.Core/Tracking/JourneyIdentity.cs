using System.Globalization;
using DDjourneys.Core.Models;

namespace DDjourneys.Core.Tracking;

/// <summary>
/// What makes a journey the same journey: planned departure of its first ride, planned arrival of its last and the lines
/// in between. Real time never alters it. The key is stored, and the Schutzengel raw data yields the same one.
/// </summary>
public static class JourneyIdentity
{
	/// <summary>Null when the journey has no ride or no planned times.</summary>
	public static string? Of(Journey journey)
	{
		List<JourneyLeg> rides = [.. journey.Rides];

		if (rides.Count == 0) return null;

		JourneyLeg first = rides[0];
		JourneyLeg last = rides[^1];

		return Compose(
			((first.Stops.Count > 0 ? first.Stops[0].ScheduledDeparture : null) ?? first.ScheduledDeparture)?.ToUnixTimeMilliseconds(),
			((last.Stops.Count > 0 ? last.Stops[^1].ScheduledArrival : null) ?? last.ScheduledArrival)?.ToUnixTimeMilliseconds(),
			rides.Select(ride => ride.Line?.Name));
	}

	public static string? Compose(long? departureMilliseconds, long? arrivalMilliseconds, IEnumerable<string?> lines) =>
		departureMilliseconds is null || arrivalMilliseconds is null
			? null
			: string.Create(CultureInfo.InvariantCulture, $"{departureMilliseconds}>{arrivalMilliseconds}#{string.Join('|', lines.Select(Normalize))}");

	public static string Normalize(string? line) => (line ?? string.Empty).Trim().ToUpperInvariant();
}
