using DDjourneys.Core.Models;

namespace DDjourneys.Core.Services;

/// <summary>
/// Brings one journey up to date without searching again: every ride takes the times, platforms and states of its own
/// run (one small request per ride, all at once), also when it is already under way. Walks, tickets and notices stay as
/// the search gave them.
/// </summary>
public sealed class JourneyRefresher(DepartureService departures)
{
	/// <summary>How far a planned time may be from the ride's own.</summary>
	private static readonly TimeSpan Tolerance = TimeSpan.FromSeconds(90);

	/// <summary>A ride that should have ended this long ago is over; what is known about it stands.</summary>
	private static readonly TimeSpan Over = TimeSpan.FromMinutes(15);

	/// <returns>The journey with current times (the same object when nothing changed), or null when a ride could not be looked up.</returns>
	public async Task<Journey?> RefreshAsync(Journey journey, int timeoutSeconds,
		CancellationToken cancellationToken = default)
	{
		if (!departures.IsAvailable || !journey.Rides.Any()) return null;

		// A joined journey is brought up to date part by part, so that its parts (which following uses) stay current too.
		if (journey.Parts is { } parts)
		{
			Journey?[] fresh = await Task.WhenAll(
				parts.Select(part => part.Rides.Any() ? RefreshAsync(part, timeoutSeconds, cancellationToken) : Task.FromResult<Journey?>(part)))
				.ConfigureAwait(false);

			if (fresh.Any(part => part is null)) return null;

			return fresh.Zip(parts).All(pair => ReferenceEquals(pair.First, pair.Second))
				? journey
				: ViaRouting.Join([.. fresh.OfType<Journey>()], [.. journey.Stays.Select(stay => stay.Stop)]);
		}

		JourneyLeg?[] legs = await Task.WhenAll(
			journey.Legs.Select(
				leg => leg.IsRide ? RideAsync(leg, timeoutSeconds, cancellationToken) : Task.FromResult<JourneyLeg?>(leg)))
			.ConfigureAwait(false);

		if (legs.Any(leg => leg is null)) return null;

		return legs.Zip(journey.Legs).All(pair => ReferenceEquals(pair.First, pair.Second))
			? journey
			: journey with { Legs = [.. legs.OfType<JourneyLeg>()] };
	}

	private async Task<JourneyLeg?> RideAsync(JourneyLeg leg, int timeoutSeconds, CancellationToken cancellationToken)
	{
		// Only the VVO names the course of a ride in its journeys; without it (TRIAS) the search has to be repeated.
		if (leg.Vehicle?.StatelessId is not { Length: > 0 } course
			|| leg.Line is not { } line
			|| leg.ScheduledDeparture is not { } departs
			|| leg.ScheduledArrival is not { } arrives)
		{
			return null;
		}

		DateTimeOffset now = DateTimeOffset.UtcNow;
		DateTimeOffset end = leg.EffectiveArrival ?? arrives;

		if (end < now - Over) return leg;

		// The service gives the departure of the stop it is asked at and arrivals everywhere else. Before the ride the
		// departure counts, so it is asked where the ride starts; under way it no longer knows it there, but where it ends.
		bool underWay = (leg.EffectiveDeparture ?? departs) <= now;

		IReadOnlyList<RunStop> run = await departures.GetRunAsync(
			new Departure
			{
				Id = course,
				StopId = underWay ? leg.To.Id : leg.From.Id,
				Line = line,
				Scheduled = underWay ? arrives : departs,
				Realtime = underWay ? leg.RealtimeArrival : leg.RealtimeDeparture,
				IsArrival = underWay
			},
			timeoutSeconds, cancellationToken).ConfigureAwait(false);

		// In its last minute a ride is not listed any more: what is known about it stands.
		return Apply(leg, run) ?? (end <= now + TimeSpan.FromMinutes(1) ? leg : null);
	}

	/// <summary>
	/// The ride with the times, platforms and states of <paramref name="run"/>; the leg itself when they are the same,
	/// null when the run does not call where the ride ends at its planned time. Another stop the run lists at another time
	/// (it names the arrival where the vehicle waits) keeps what was known.
	/// </summary>
	public static JourneyLeg? Apply(JourneyLeg leg, IReadOnlyList<RunStop> run)
	{
		if (leg.Stops.Count < 2) return null;

		List<StopTime> stops = [with(capacity: leg.Stops.Count)];
		bool known = false;
		int next = 0;

		for (int i = 0; i < leg.Stops.Count; i++)
		{
			StopTime stop = leg.Stops[i];
			int at = IndexOf(run, stop, next);

			if (at < 0)
			{
				if (i == leg.Stops.Count - 1) return null;

				stops.Add(stop);

				continue;
			}

			stops.Add(Apply(stop, run[at]));
			known |= run[at].State != DepartureState.Unknown;
			next = at + 1;
		}

		bool cancelled = stops.All(stop => stop.IsCancelled) || (leg.IsCancelled && !known);

		if (cancelled == leg.IsCancelled && stops.SequenceEqual(leg.Stops)) return leg;

		return leg with
		{
			Stops = stops,
			RealtimeDeparture = stops[0].RealtimeDeparture ?? leg.RealtimeDeparture,
			RealtimeArrival = stops[^1].RealtimeArrival ?? leg.RealtimeArrival,
			DeparturePlatform = stops[0].Platform ?? leg.DeparturePlatform,
			DeparturePlatformKind = stops[0].Platform is null ? leg.DeparturePlatformKind : stops[0].PlatformKind,
			ArrivalPlatform = stops[^1].Platform ?? leg.ArrivalPlatform,
			ArrivalPlatformKind = stops[^1].Platform is null ? leg.ArrivalPlatformKind : stops[^1].PlatformKind,
			IsCancelled = cancelled
		};
	}

	/// <summary>A run knows one time per stop, so its delay moves the planned arrival and departure alike.</summary>
	private static StopTime Apply(StopTime stop, RunStop now)
	{
		StopTime fresh = stop with
		{
			RealtimeArrival = stop.ScheduledArrival + now.Delay ?? stop.RealtimeArrival,
			RealtimeDeparture = stop.ScheduledDeparture + now.Delay ?? stop.RealtimeDeparture,
			Occupancy = now.Occupancy == OccupancyLevel.Unknown ? stop.Occupancy : now.Occupancy
		};

		if (!string.IsNullOrWhiteSpace(now.Station.Platform))
		{
			fresh = fresh with { Platform = now.Station.Platform, PlatformKind = now.Station.PlatformKind };
		}

		return now.State == DepartureState.Unknown || now.IsCancelled == stop.IsCancelled
			? fresh
			: fresh with { IsCancelled = now.IsCancelled, IsArrivalCancelled = false, IsDepartureCancelled = false };
	}

	private static int IndexOf(IReadOnlyList<RunStop> run, StopTime stop, int start)
	{
		for (int i = start; i < run.Count; i++)
		{
			if (Station.Same(run[i].Station, stop.Station)
				&& run[i].Scheduled is { } time
				&& ((time - stop.ScheduledArrival)?.Duration() <= Tolerance || (time - stop.ScheduledDeparture)?.Duration() <= Tolerance))
			{
				return i;
			}
		}

		return -1;
	}
}
