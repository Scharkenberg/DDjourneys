using System.Text.RegularExpressions;
using DDjourneys.Core.Diagnostics;
using DDjourneys.Core.Models;

namespace DDjourneys.Core.Services;

/// <summary>What the feeder did with the query.</summary>
public enum BikeFeederOutcome
{
	/// <summary>Feeder journeys were composed: the bike leg rides in front of the transit part.</summary>
	Composed,

	/// <summary>The query does not ask for the feeder (toggle off, the start is a stop, no coordinates).</summary>
	NotApplicable,

	/// <summary>No stop within the radius had a bike track (BRouter unreachable, or no candidate answered).</summary>
	NoBikeRoute,

	/// <summary>No transit journey left the boarding stop; the ordinary search answers instead.</summary>
	NoTransit
}

/// <summary>The feeder answer: the composed journeys, and why there are none when there are none.</summary>
public sealed record BikeFeederResult(IReadOnlyList<Journey> Journeys, BikeFeederOutcome Outcome,
	string? BoardingStop);

/// <summary>
/// "Bike to the stop": the leg in front of a journey that the passenger rides by bike, from the searched
/// start (an address, a point of interest, a position) to a boarding stop within the chosen radius, planned
/// as a real track by the BRouter service. The stop is chosen to avoid pushing: among the candidates whose
/// ride is comparable, the one with the least ascent, and the same among the stations. The transit part is an ordinary
/// provider search from each with the bike leg put in front (<see cref="InFront"/>): one journey, not a joined one.
/// </summary>
public static partial class BikeFeeder
{
	/// <summary>How many of the nearest stops around the start are asked for a bike track.</summary>
	private const int MaxNearest = 4;

	/// <summary>How many of the nearest stations within the radius are asked as well.</summary>
	private const int MaxStations = 3;

	/// <summary>
	/// The time at the stop after arriving by bike, for parking and locking it before boarding. The transit
	/// part is searched so that its first vehicle leaves after this buffer.
	/// </summary>
	public static readonly TimeSpan BoardingBuffer = TimeSpan.FromMinutes(2);

	/// <summary>
	/// What makes two rides to different stops comparable: at most this much slower than the fastest one.
	/// Only among comparable rides does the least ascent win (a stop that needs ten more minutes is not the
	/// same journey, however flat).
	/// </summary>
	public static readonly TimeSpan ComparableRide = TimeSpan.FromMinutes(5);

	/// <summary>The radius preference's range, kilometres.</summary>
	public const int MinRadiusKm = 1;

	/// <summary>The radius preference's range, kilometres.</summary>
	public const int MaxRadiusKm = 5;

	/// <summary>
	/// The notice the ordinary journeys carry when the feeder could not run: a stable marker the app words in
	/// the user's language when it shows it (the core library has no strings); the technical view shows it as
	/// it is.
	/// </summary>
	public const string UnavailableNotice = "dd: bike-feeder-unavailable";

	/// <summary>The radius around the start within which stops are considered, metres: the preference clamped to its range.</summary>
	public static int RadiusMeters(RoutingPreferences routing) =>
		Math.Clamp(routing.BikeFeederRadiusKm, MinRadiusKm, MaxRadiusKm) * 1000;

	/// <summary>
	/// True when the query asks for the feeder and it can apply: the start is an address, a point of interest
	/// or a position with coordinates — a stop needs no bike leg, the passenger boards there. A stop-over is
	/// composed separately (see <c>JourneyService</c>): the two special modes are not stacked on one query.
	/// </summary>
	public static bool Applies(JourneyQuery query) =>
		query.Routing.BikeFeeder
		&& !query.From.IsStation
		&& query.From.Latitude is not null
		&& query.From.Longitude is not null;

	/// <summary>True when the journey starts with the feeder leg (a bike leg in front of the first ride).</summary>
	public static bool IsFeeder(Journey journey) =>
		journey.Legs.Count > 0 && journey.Legs[0].Mode == TransitMode.Bike;

	/// <summary>
	/// The feeder journeys of one provider: the boarding stops are chosen from the stops within the radius (the
	/// <paramref name="stopsNear"/> delegate; the nearest ones and the nearest stations), each with its bike track (<paramref name="route"/>, cached by the client); the transit part is the provider's own
	/// search (<paramref name="search"/>) from the boarding stop, asked without the feeder, and every answer
	/// gets the bike leg fitted in front of it. Without a boarding stop or without transit the feeder does not
	/// run; the caller answers with the ordinary search.
	/// </summary>
	public static async Task<BikeFeederResult> ComposeAsync(
		Func<JourneyQuery, CancellationToken, Task<JourneyResult>> search,
		Func<double, double, int, CancellationToken, Task<IReadOnlyList<NearbyStop>>> stopsNear,
		Func<double, double, double, double, CancellationToken, Task<BikeRoute?>> route,
		JourneyQuery query,
		CancellationToken cancellationToken = default)
	{
		if (!Applies(query)) return new BikeFeederResult([], BikeFeederOutcome.NotApplicable, null);

		Location from = query.From;
		int radius = RadiusMeters(query.Routing);

		IReadOnlyList<NearbyStop> stops;

		try
		{
			stops = await stopsNear(from.Latitude!.Value, from.Longitude!.Value, radius,
				cancellationToken).ConfigureAwait(false);
		}
		catch (OperationCanceledException)
		{
			throw;
		}
		catch (Exception ex)
		{
			DiagnosticLog.Write($"[Bike] the stops around the start failed ({ex.Message}); no feeder");

			return new BikeFeederResult([], BikeFeederOutcome.NoBikeRoute, null);
		}

		NearbyStop[] placed =
			[.. stops.Where(stop => stop.Stop.Latitude is not null && stop.Stop.Longitude is not null).OrderBy(stop => stop.DistanceMeters)];

		// The nearest stops alone would never reach the station a few kilometres away, which is what the bike is for.
		NearbyStop[] asked = [.. placed.Take(MaxNearest).Union(placed.Where(stop => IsRail(stop.Stop)).Take(MaxStations))];

		if (asked.Length == 0)
		{
			DiagnosticLog.Write($"[Bike] no stop within {radius} m of '{from.Name}'; no feeder");

			return new BikeFeederResult([], BikeFeederOutcome.NoBikeRoute, null);
		}

		// The tracks are asked in parallel: offline, every candidate would otherwise hold the search for its
		// own timeout.
		(NearbyStop Stop, BikeRoute? Route)[] tracks =
			await Task.WhenAll(asked.Select(stop => AskAsync(route, from, stop, cancellationToken)))
			.ConfigureAwait(false);

		(Location Stop, BikeRoute Route)[] reachable =
			[.. tracks.Where(track => track.Route is not null).Select(track => (track.Stop.Stop, track.Route!))];

		if (reachable.Length == 0)
		{
			DiagnosticLog.Write($"[Bike] no bike track from '{from.Name}' to any of {asked.Length} stop(s); no feeder");

			return new BikeFeederResult([], BikeFeederOutcome.NoBikeRoute, null);
		}

		// The best stop close by and, when that is none, the best station: which one is quicker, the timetable tells.
		List<(Location Stop, BikeRoute Route)> boardings = [Board(reachable)];

		if (!IsRail(boardings[0].Stop) && reachable.Where(stop => IsRail(stop.Stop)).ToArray() is { Length: > 0 } stations)
		{
			boardings.Add(Board(stations));
		}

		List<Journey>[] found =
			await Task.WhenAll(boardings.Select(boarding => FromAsync(search, query, boarding.Stop, boarding.Route, cancellationToken)))
			.ConfigureAwait(false);

		List<Journey> composed = Merge([.. found.Where(list => list.Count > 0)], query.SearchMode);
		string names = string.Join("' and '", boardings.Select(boarding => boarding.Stop.Name));

		if (composed.Count == 0)
		{
			DiagnosticLog.Write($"[Bike] no transit from '{names}' that fits the bike ride; the ordinary search answers");

			return new BikeFeederResult([], BikeFeederOutcome.NoTransit, boardings[0].Stop.Name);
		}

		DiagnosticLog.Write(
			$"[Bike] {composed.Count} journey(s) with a bike leg to '{names}' ({string.Join(", ", boardings.Select(boarding => $"{boarding.Route.Duration.TotalMinutes:0.#} min +{boarding.Route.AscentMeters} m"))}), {reachable.Length} of {asked.Length} stop(s) reachable");

		return new BikeFeederResult(composed, BikeFeederOutcome.Composed, boardings[0].Stop.Name);
	}

	/// <summary>The journeys from one boarding stop with the bike leg in front; empty when there are none.</summary>
	private static async Task<List<Journey>> FromAsync(Func<JourneyQuery, CancellationToken, Task<JourneyResult>> search,
		JourneyQuery query, Location boarding, BikeRoute track, CancellationToken cancellationToken)
	{
		// Departure: the first vehicle may leave once the bike is there and parked. Arrival: the transit part
		// has to reach the destination by the asked time, and the bike is fitted in front of whatever it found.
		JourneyQuery transit =
			new()
			{
				From = boarding,
				To = query.To,
				DateTime = query.SearchMode == JourneySearchMode.Arrival ? query.DateTime : query.DateTime + track.Duration + BoardingBuffer,
				SearchMode = query.SearchMode,
				MaxResults = Math.Max(1, query.MaxResults),
				TimeoutSeconds = query.TimeoutSeconds,
				Routing = query.Routing with { BikeFeeder = false }
			};

		JourneyResult part = await search(transit, cancellationToken).ConfigureAwait(false);

		return part.Outcome == JourneyOutcome.Found
			? [.. part.Journeys.Select(journey => Compose(query, query.From, boarding, track, journey)).OfType<Journey>()]
			: [];
	}

	/// <summary>
	/// The answers from several boarding stops as one list. It reaches only as far as the shortest of them (what follows
	/// would lack that stop's journeys), and leaves out what a journey from another stop beats: it leaves no earlier,
	/// arrives no later and has no more rides.
	/// </summary>
	private static List<Journey> Merge(List<Journey>[] lists, JourneySearchMode mode)
	{
		if (lists.Length < 2) return lists.Length == 0 ? [] : lists[0];

		bool arrival = mode == JourneySearchMode.Arrival;
		DateTimeOffset? Key(Journey journey) => JourneyWindow.SortKey(journey, mode);
		DateTimeOffset? reach = arrival ? lists.Max(list => list.Min(Key)) : lists.Min(list => list.Max(Key));

		bool Beaten(Journey journey, int own) => lists.Index().Any(list => list.Index != own && list.Item.Exists(other =>
		{
			TimeSpan? later = JourneyWindow.PlannedStart(other) - JourneyWindow.PlannedStart(journey);
			TimeSpan? sooner = JourneyWindow.PlannedEnd(journey) - JourneyWindow.PlannedEnd(other);
			int fewer = journey.Rides.Count() - other.Rides.Count();

			return later >= TimeSpan.Zero && sooner >= TimeSpan.Zero && fewer >= 0
				&& (later > TimeSpan.Zero || sooner > TimeSpan.Zero || fewer > 0 || list.Index < own);
		}));

		return JourneyWindow.Order(
			lists.Index().SelectMany(list => list.Item.Where(journey => (arrival ? Key(journey) >= reach : Key(journey) <= reach) && !Beaten(journey, list.Index))),
			mode);
	}

	/// <summary>A stop of trains, by its name: no provider says what calls at the stops of an area.</summary>
	private static bool IsRail(Location stop) => RailName().IsMatch(stop.Name);

	[GeneratedRegex(@"\b(?:Hauptbahnhof|Bahnhof|Hbf|Bf|Haltepunkt|Hp|S-Bahn|S-Bahnhof)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
	private static partial Regex RailName();

	/// <summary>
	/// The boarding stop: among the candidates whose ride is comparable (at most
	/// <see cref="ComparableRide"/> slower than the fastest one) the one with the least ascent — the one
	/// without pushing. Ties go to the faster ride, then to the shorter one, then to the stop's id; the
	/// rule is deterministic.
	/// </summary>
	public static (Location Stop, BikeRoute Route) Board(
		IReadOnlyList<(Location Stop, BikeRoute Route)> candidates)
	{
		if (candidates.Count == 0)
		{
			throw new ArgumentException("The boarding choice needs at least one candidate.", nameof(candidates));
		}

		TimeSpan fastest = candidates.Min(candidate => candidate.Route.Duration);

		return candidates.Where(candidate => candidate.Route.Duration <= fastest + ComparableRide)
			.OrderBy(candidate => candidate.Route.AscentMeters).ThenBy(candidate => candidate.Route.Duration)
			.ThenBy(candidate => candidate.Route.DistanceMeters)
			.ThenBy(candidate => candidate.Stop.Id, StringComparer.Ordinal).First();
	}

	/// <summary>
	/// The same journey with one notice added. The copy keeps everything a provider journey carries — its
	/// session, its fares, its raw data: a hint the app adds while planning must not degrade the journey it
	/// explains.
	/// </summary>
	public static Journey WithNotice(Journey journey, string notice) =>
		journey with
		{
			Notices = [.. journey.Notices.Where(item => !string.Equals(item, notice, StringComparison.Ordinal)), notice]
		};

	/// <summary>
	/// One journey with the bike leg in front: the leg arrives at the boarding stop one boarding buffer before
	/// the transit part leaves, and starts one bike ride earlier. A "leave at" search never starts before the
	/// asked time — a transit journey that would need that is dropped, not shown as an impossible connection.
	/// An "arrive by" search fits the bike in front of whatever the transit part offered.
	/// </summary>
	private static Journey? Compose(JourneyQuery query, Location from, Location boarding, BikeRoute track,
		Journey transit)
	{
		if (transit.Legs.Count == 0 || JourneyWindow.PlannedStart(transit) is not { } boards) return null;

		if (query.SearchMode == JourneySearchMode.Departure && boards - BoardingBuffer - track.Duration < query.DateTime) return null;

		return InFront(
			new()
			{
				Mode = TransitMode.Bike,
				From = StationOf(from),
				To = StationOf(boarding),
				Path = track.Path,
				ScheduledDeparture = boards - BoardingBuffer - track.Duration,
				ScheduledArrival = boards - BoardingBuffer,
				DistanceMeters = track.DistanceMeters,
				AscentMeters = track.AscentMeters,
				DescentMeters = track.DescentMeters
			},
			transit);
	}

	/// <summary>
	/// The transit journey with the bike leg in front, moved so that it arrives one boarding buffer before the first
	/// vehicle leaves. The fares stay (the bike adds none).
	/// </summary>
	public static Journey InFront(JourneyLeg bike, Journey transit)
	{
		if (JourneyWindow.PlannedStart(transit) is { } boards && bike.ScheduledArrival is { } arrives)
		{
			TimeSpan moved = boards - BoardingBuffer - arrives;
			bike = bike with { ScheduledDeparture = bike.ScheduledDeparture + moved, ScheduledArrival = arrives + moved };
		}

		return JourneySplice.Assemble(transit, [JourneySegment.Of(bike), JourneySegment.Of(transit)], keepFares: true, origin: bike.From)
			with { ProviderData = transit.ProviderData };
	}

	/// <summary>A feeder journey from the boarding stop on, as the provider knows it; every other journey as it is.</summary>
	public static Journey WithoutBike(Journey journey) =>
		IsFeeder(journey)
			? JourneySplice.Assemble(journey, [JourneySplice.Slice(journey, 1, journey.Legs.Count)], keepFares: true, origin: journey.Legs[0].To)
				with { ProviderData = journey.ProviderData }
			: journey;

	private static async Task<(NearbyStop Stop, BikeRoute? Route)> AskAsync(
		Func<double, double, double, double, CancellationToken, Task<BikeRoute?>> route, Location from,
		NearbyStop stop, CancellationToken cancellationToken)
	{
		try
		{
			BikeRoute? track = await route(from.Latitude!.Value, from.Longitude!.Value,
				stop.Stop.Latitude!.Value, stop.Stop.Longitude!.Value,
				cancellationToken).ConfigureAwait(false);

			return (stop, track);
		}
		catch (OperationCanceledException)
		{
			throw;
		}
		catch (Exception ex)
		{
			DiagnosticLog.Write($"[Bike] the track to '{stop.Stop.Name}' failed ({ex.Message})");

			return (stop, null);
		}
	}

	private static Station StationOf(Location place) =>
		new()
		{
			Id = place.Id ?? string.Empty,
			ProviderId = place.ProviderId,
			Name = place.Name,
			Place = place.Place,
			Latitude = place.Latitude,
			Longitude = place.Longitude
		};
}
