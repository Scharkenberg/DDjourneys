using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.CompilerServices;
using DDjourneys.Core.Diagnostics;
using DDjourneys.Core.Models;
using DDjourneys.Core.Providers.Vvo.Models;
using DDjourneys.Core.Providers.Vvo.Parsing;

namespace DDjourneys.Core.Providers.Vvo.Mapping;

/// <summary>Maps VVO provider DTOs into DDjourneys domain models: orchestrates the sub-mappers.</summary>
public static class VvoJourneyMapper
{
	/// <summary>The provider-native route a mapped journey came from, with the response's session and status: what tracking needs as raw data.</summary>
	public sealed record VvoConnection(VvoRoute Route, string? SessionId, VvoStatus? Status)
	{
		/// <summary>When the route was mapped: the answer of a search is only good for a while (session, real-time state).</summary>
		public DateTimeOffset MappedAt { get; } = DateTimeOffset.UtcNow;
	}

	// The journeys a search produced are exactly the ones the user can ask to follow: their routes stay
	// reachable here (weakly: the table forgets a route once no journey holds it) instead of being requeried. The key is
	// the route, not the journey: a copy with fresh times (JourneyRefresher) is still the same connection.
	private static readonly ConditionalWeakTable<VvoRoute, VvoConnection> Connections = [];

	/// <summary>The VVO route this journey was mapped from, while the journey (or a copy of it) is alive.</summary>
	public static bool TryGetConnection(Journey journey, [NotNullWhen(true)] out VvoConnection? connection)
	{
		connection = null;

		return journey.ProviderData is VvoRoute route && Connections.TryGetValue(route, out connection);
	}

	public static IReadOnlyList<Journey> Map(VvoTripResponse response, Location? origin = null,
		Location? destination = null, DateTimeOffset? requested = null, bool arrival = false, WalkingPace pace = WalkingPace.Normal)
	{
		List<Journey> journeys = [with(capacity: response.Routes.Count)];

		foreach (VvoRoute route in response.Routes)
		{
			Journey? mapped;

			try
			{
				mapped = MapJourney(route, response.SessionId, origin, destination, requested, arrival, pace);
			}
			catch (InvalidOperationException ex)
			{
				// One route the mapper cannot read (a ride without stops and without neighbours) is dropped;
				// the other journeys of the answer are still good.
				DiagnosticLog.Write($"[VVO] a route of the answer was skipped: {ex.Message}");

				continue;
			}

			if (mapped is { } journey)
			{
				journeys.Add(journey);

				// Remembered while the exact pair is at hand: routes the mapper drops would shift any index.
				Connections.AddOrUpdate(route, new VvoConnection(route, response.SessionId, response.Status));
			}
		}

		return journeys;
	}

	private static Journey? MapJourney(VvoRoute route, string? sessionId, Location? start,
		Location? goal, DateTimeOffset? requested, bool arrival, WalkingPace pace)
	{
		Station? origin = VvoStopMapper.ToStation(start);
		Station? destination = VvoStopMapper.ToStation(goal);
		List<JourneyLeg> legs = [];

		// The transfers wait until the legs around them are known: the one before and the one after by their count.
		List<(VvoPartialRoute Route, int Leg)> changes = [];

		for (int i = 0; i < route.PartialRoutes.Count; i++)
		{
			VvoPartialRoute part = route.PartialRoutes[i];

			if (VvoTransferMapper.IsTransfer(part))
			{
				changes.Add((part, legs.Count));

				continue;
			}

			// Where a ride without stops ends, the parts behind it or the searched place say.
			Station? follows =
				part.RegularStops.Count > 0 ? null
				: route.PartialRoutes.Skip(i + 1).Select(VvoStopMapper.GetFirstStation).FirstOrDefault(station => station is not null) ?? destination;

			legs.Add(VvoLegMapper.MapLeg(part, legs.LastOrDefault()?.To ?? origin, follows, route.RouteCancelled,
				VvoPathMapper.MapPath(route, part)));
		}

		List<JourneyTransfer> transfers = [];
		TimeSpan offRoad = TimeSpan.Zero;

		if (legs.Count > 0)
		{
			transfers.AddRange(changes.Select(change => VvoTransferMapper.MapTransfer(change.Route, legs,
				change.Leg > 0 ? change.Leg - 1 : null, change.Leg < legs.Count ? change.Leg : null,
				VvoPathMapper.MapPath(route, change.Route))));

			if (changes is [{ Leg: 0 }, ..]) Lengthen(0, VvoTransferMapper.OffRoad(start, transfers[0].Path, atStart: true, pace));
			if (changes is [.., var last] && last.Leg == legs.Count) Lengthen(^1, VvoTransferMapper.OffRoad(goal, transfers[^1].Path, atStart: false, pace));
		}
		else if (WalkOnly(route, start, goal, requested, arrival, pace) is { } walk)
		{
			// Nothing but a footpath (origin and destination are a short walk apart): the walk is the journey.
			legs.Add(walk);
		}
		else
		{
			return null;
		}

		DiagnosticLog.Write($"[VVO] route {route.RouteId}, {route.Duration} min: {string.Join(", ", route.PartialRoutes.Select(part => $"{part.Mot?.Type} {part.Mot?.Name} {part.Duration} min {part.RegularStops.Count} stops"))}; path points {string.Join('/', legs.Select(leg => leg.Path.Count))}");

		return new Journey
		{
			From = legs[0].From,
			To = legs[^1].To,
			Origin = VvoStopMapper.WithPlaceFrom(origin, legs[0].From),
			Destination = VvoStopMapper.WithPlaceFrom(destination, legs[^1].To),
			Legs = legs,
			Transfers = transfers,
			Id = route.RouteId.ToString(CultureInfo.InvariantCulture),
			ProviderId = VvoProviderInfo.Id,
			ProviderData = route,
			Fares = VvoFareMapper.Map(route),
			Context = string.IsNullOrWhiteSpace(sessionId) ? null : sessionId,
			PlannedDuration = TimeSpan.FromMinutes(route.Duration) + offRoad
		};

		void Lengthen(Index at, TimeSpan extra)
		{
			transfers[at] = transfers[at] with { Duration = transfers[at].Duration + extra };
			offRoad += extra;
		}
	}

	/// <summary>
	/// A route that consists of a single footpath. VVO describes it as a transfer without stops, so the leg is
	/// built from what is known: the searched places (or the stops the route lists), the route's duration and
	/// the time that was asked for.
	/// </summary>
	private static JourneyLeg? WalkOnly(VvoRoute route, Location? origin, Location? destination,
		DateTimeOffset? requested, bool arrival, WalkingPace pace)
	{
		IReadOnlyList<VvoPartialRoute> parts = route.PartialRoutes;

		VvoPartialRoute? footpath =
			parts.FirstOrDefault(
				part => string.Equals(part.Mot?.Type, "Footpath", StringComparison.OrdinalIgnoreCase));

		if (footpath is null) return null;

		StopTime[] listed = [.. parts.SelectMany(part => part.RegularStops).Select(VvoStopMapper.MapStop)];

		Station? from = VvoStopMapper.ToStation(origin) ?? listed.FirstOrDefault()?.Station;
		Station? to = VvoStopMapper.ToStation(destination) ?? listed.LastOrDefault()?.Station;

		if (from is null || to is null) return null;

		int minutes = parts.Sum(part => Math.Max(0, part.Duration));

		(double Latitude, double Longitude)[] path = [.. parts.SelectMany(part => VvoPathMapper.MapPath(route, part))];

		TimeSpan duration = TimeSpan.FromMinutes(minutes > 0 ? minutes : Math.Max(1, route.Duration))
			+ VvoTransferMapper.OffRoad(origin, path, atStart: true, pace)
			+ (path.Length > 2 ? VvoTransferMapper.OffRoad(destination, path, atStart: false, pace) : TimeSpan.Zero);

		DateTimeOffset? start = listed.FirstOrDefault()?.ScheduledDeparture ?? listed.FirstOrDefault()?.ScheduledArrival;
		DateTimeOffset? end = listed.LastOrDefault()?.ScheduledArrival ?? listed.LastOrDefault()?.ScheduledDeparture;

		if (start is null && end is null && requested is { } asked)
		{
			if (arrival)
			{
				end = asked;
			}
			else
			{
				start = asked;
			}
		}

		start ??= end - duration;
		end ??= start + duration;

		return new JourneyLeg
		{
			Mode = TransitMode.Walk,
			From = from,
			To = to,
			Path = path,
			ScheduledDeparture = start,
			ScheduledArrival = end,
			Id = footpath.PartialRouteId.ToString(CultureInfo.InvariantCulture),
			ProviderData = footpath,
			Notices = VvoNoticeParser.Parse(footpath.Infos)
		};
	}
}
