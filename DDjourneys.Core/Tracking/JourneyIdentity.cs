using System.Globalization;
using DDjourneys.Core.Models;

namespace DDjourneys.Core.Tracking;

/// <summary>One ride of a <see cref="JourneyIdentity"/>: planned line and planned times.</summary>
public sealed record RideIdentity(
	string Line,
	long? DepartureMilliseconds,
	long? ArrivalMilliseconds);

/// <summary>
/// What makes a journey the same journey: its ride lines and planned timing, from planned values only, so
/// real-time changes never alter it. <see cref="Key"/> is the portable, persisted match key (first departure,
/// last arrival and the line sequence): every representation of the same journey agrees on it, including the
/// Schutzengel raw data, which knows nothing else.
/// </summary>
public sealed record JourneyIdentity
{
	public IReadOnlyList<RideIdentity> Rides { get; init; } = [];

	/// <summary>Planned departure of the first ride (UTC milliseconds).</summary>
	public long? DepartureMilliseconds => Rides.Count == 0 ? null : Rides[0].DepartureMilliseconds;

	/// <summary>Planned arrival of the last ride (UTC milliseconds).</summary>
	public long? ArrivalMilliseconds => Rides.Count == 0 ? null : Rides[^1].ArrivalMilliseconds;

	/// <summary>The persisted match key; null when the journey has no ride or no planned times.</summary>
	public string? Key =>
		Compose(
			DepartureMilliseconds,
			ArrivalMilliseconds,
			Rides.Select(ride => ride.Line));

	public static JourneyIdentity? Of(Journey journey)
	{
		ArgumentNullException.ThrowIfNull(journey);

		List<JourneyLeg> rides = [.. journey.Rides];

		if (rides.Count == 0)
		{
			return null;
		}

		var identity =
			new JourneyIdentity
			{
				Rides = [.. rides.Select(ToRide)]
			};

		return identity.Key is null ? null : identity;
	}

	public static string? Compose(
		long? departureMilliseconds,
		long? arrivalMilliseconds,
		IEnumerable<string?> lines)
	{
		ArgumentNullException.ThrowIfNull(lines);

		if (departureMilliseconds is null || arrivalMilliseconds is null)
		{
			return null;
		}

		string joined =
			string.Join(
				"|",
				lines.Select(Normalize));

		return string.Create(
			CultureInfo.InvariantCulture,
			$"{departureMilliseconds}>{arrivalMilliseconds}#{joined}");
	}

	public static string Normalize(string? line) =>
		(line ?? string.Empty).Trim().ToUpperInvariant();

	private static RideIdentity ToRide(JourneyLeg ride)
	{
		StopTime? first = ride.Stops.Count > 0 ? ride.Stops[0] : null;
		StopTime? last = ride.Stops.Count > 0 ? ride.Stops[^1] : null;

		return new RideIdentity(
			Normalize(ride.Line?.Name),
			(first?.ScheduledDeparture ?? ride.ScheduledDeparture)?.ToUnixTimeMilliseconds(),
			(last?.ScheduledArrival ?? ride.ScheduledArrival)?.ToUnixTimeMilliseconds());
	}
}
