using DDjourneys.Core.Diagnostics;
using DDjourneys.Core.Models;
using DDjourneys.Core.Tracking;

namespace DDjourneys.Core.Services;

/// <summary>
/// Stopovers for any start and destination. A provider is asked for a single one first; what it answers is checked: a
/// journey counts only when it really passes the stop (a stop of one of its rides, a transfer, or a walk past it) and
/// stays as long as asked. Otherwise, and always with several stopovers (no VVO interface takes a second one), the
/// journeys are put together from ordinary searches, one per section from each place to the next.
/// </summary>
public static class ViaRouting
{
	/// <summary>A stop closer to the stop-over than this is the stop-over (platforms of one stop lie apart).</summary>
	public const double SameStopMeters = 120;

	/// <summary>The first section is searched from this many times on at once, <see cref="StartStep"/> apart.</summary>
	private const int Starts = 5;

	/// <summary>About as long as one answer reaches in the city.</summary>
	private static readonly TimeSpan StartStep = TimeSpan.FromMinutes(10);

	/// <summary>At most this many ways through the first section are followed to the end; many of them meet in one vehicle later.</summary>
	private const int Candidates = 16;

	/// <summary>A later section is searched for this many journeys at once, spread over all, then for those still open.</summary>
	private const int AtOnce = 4;

	/// <summary>Riding on may arrive this much later than turning back at a stopover where nobody wants to stay.</summary>
	private static readonly TimeSpan TurningBack = TimeSpan.FromMinutes(10);

	/// <summary>A vehicle that waits longer than this at a stopover is one to get off and on again.</summary>
	private static readonly TimeSpan LongestHalt = TimeSpan.FromMinutes(2);

	/// <summary>True when the journey goes through the place.</summary>
	public static bool Passes(Journey journey, Location via)
	{
		if (Matches(journey.From, via) || Matches(journey.To, via)) return true;

		foreach (JourneyLeg leg in journey.Legs)
		{
			if (Matches(leg.From, via)
				|| Matches(leg.To, via)
				|| leg.Stops.Any(stop => Matches(stop.Station, via)))
			{
				return true;
			}
		}

		return journey.Transfers.Any(
			transfer => (transfer.Location is { } place && Matches(place, via))
				|| Matches(transfer.From, via)
				|| Matches(transfer.To, via));
	}

	/// <summary>
	/// True when the journey is one through all <paramref name="stops"/> with the stays asked for: the one test for what a
	/// provider answers and for every alternative. A joined journey is (its sections lead from stopover to stopover).
	/// </summary>
	public static bool Keeps(Journey journey, IReadOnlyList<Stopover> stops) =>
		journey.Parts is not null || stops.All(stop => Passes(journey, stop.Place) && KeepsDwell(journey, stop.Place, stop.Minutes));

	/// <summary>True when the leg starts, ends or stops at the place.</summary>
	public static bool Calls(JourneyLeg leg, Location place) =>
		Matches(leg.From, place) || Matches(leg.To, place) || leg.Stops.Any(stop => Matches(stop.Station, place));

	/// <summary>The stay asked for at this stop; zero without one.</summary>
	public static TimeSpan StayAt(IReadOnlyList<Stopover> stops, Station stop) =>
		stops.FirstOrDefault(asked => Matches(stop, asked.Place)) is { Minutes: > 1 } stay ? TimeSpan.FromMinutes(stay.Minutes) : TimeSpan.Zero;

	/// <summary>After how many rides the place is behind the passenger; null when no leg calls there.</summary>
	public static int? RidesTo(Journey journey, Location place)
	{
		int rides = 0;

		foreach (JourneyLeg leg in journey.Legs)
		{
			if (leg.IsRide) rides++;
			if (Calls(leg, place)) return rides;
		}

		return null;
	}

	/// <summary>The stops where the journey goes through one of the places on board, without getting off there.</summary>
	public static IReadOnlyList<StopTime> PassedStops(Journey journey, IEnumerable<Stopover> stops) =>
		[.. stops
			.Where(stop => !journey.Legs.Any(leg => Matches(leg.From, stop.Place) || Matches(leg.To, stop.Place)))
			.Select(stop => journey.Legs.SelectMany(leg => leg.Stops).FirstOrDefault(halt => Matches(halt.Station, stop.Place)))
			.OfType<StopTime>()];

	/// <summary>
	/// How long the journey stays at the stop-over. The gap between the legs around it when it changes
	/// vehicles (or walks) there; the stop's own dwell when it stays on board; zero when it only passes
	/// through without stopping. Null when there is no stay to measure (the journey starts or ends there,
	/// or the timetable shows no stop at all) - a dwell the timetable cannot prove is not a broken one.
	/// </summary>
	public static TimeSpan? DwellOf(Journey journey, Location via)
	{
		if (Matches(journey.From, via) || Matches(journey.To, via)) return null;

		for (int i = 0; i < journey.Legs.Count; i++)
		{
			JourneyLeg leg = journey.Legs[i];

			// The journey changes vehicles (or walks) at the stop-over: the gap between the legs around it.
			// It goes on from the stop-over itself, or - when it walks to a neighbouring stop first - with
			// the next leg, wherever that starts: the stay is the time until the journey moves on.
			if (Matches(leg.To, via)
				&& i + 1 < journey.Legs.Count
				&& leg.EffectiveArrival is { } at
				&& (journey.Legs.Skip(i + 1).FirstOrDefault(next => Matches(next.From, via)) ?? journey.Legs[i + 1])
					.EffectiveDeparture is { } from)
			{
				return from >= at ? from - at : TimeSpan.Zero;
			}

			// The stop-over is where this leg starts, reached from a neighbouring stop: the same gap.
			if (i > 0
				&& Matches(leg.From, via)
				&& journey.Legs[i - 1].EffectiveArrival is { } came
				&& leg.EffectiveDeparture is { } goes)
			{
				return goes >= came ? goes - came : TimeSpan.Zero;
			}

			// The vehicle stays on board through the stop-over: the stop's own dwell there. Only a stop the
			// ride passes through has one - where it boards or alights there is one time, not a stay.
			if (!Matches(leg.From, via)
				&& !Matches(leg.To, via)
				&& leg.Stops.FirstOrDefault(stop => Matches(stop.Station, via)) is { } halt)
			{
				return halt.EffectiveDeparture is { } leave
					&& halt.EffectiveArrival is { } arrive
					&& leave >= arrive ? leave - arrive : TimeSpan.Zero;
			}
		}

		return null;
	}

	/// <summary>
	/// True when the journey waits at the stop-over as long as asked: from two minutes on,
	/// with one minute of tolerance for scheduled rounding. A dwell the timetable cannot show (null)
	/// counts as kept - a journey the app cannot judge is not dropped for it.
	/// </summary>
	public static bool KeepsDwell(Journey journey, Location via, int viaMinutes) =>
		viaMinutes <= 1
		|| DwellOf(journey, via) is not { } dwell
		|| dwell >= TimeSpan.FromMinutes(viaMinutes - 1);

	/// <summary>
	/// The query without stopovers that are none: the start or the destination itself, or the same place twice in a row
	/// (it keeps the longer stay).
	/// </summary>
	public static JourneyQuery Normalize(JourneyQuery query)
	{
		if (query.Stopovers.Count == 0) return query;

		List<Stopover> stops = [];

		foreach (Stopover stop in query.Stopovers)
		{
			if (!SamePlace(stop.Place, stops.Count > 0 ? stops[^1].Place : query.From))
			{
				stops.Add(stop);
			}
			else if (stops.Count > 0 && stop.Minutes > stops[^1].Minutes)
			{
				stops[^1] = stop;
			}
		}

		if (stops.Count > 0 && SamePlace(stops[^1].Place, query.To))
		{
			stops.RemoveAt(stops.Count - 1);
		}

		return stops.Count == query.Stopovers.Count ? query : query with { Stopovers = stops };
	}

	/// <summary>
	/// One ordinary query per section, from each place to the next. The stopover itself is meant, not a stop
	/// <paramref name="nearby"/>: with neighbouring stops allowed the fastest section ends at the one before it, and the
	/// passenger walks to the stopover and back again.
	/// </summary>
	public static JourneyQuery[] Sections(JourneyQuery query, bool nearby = false)
	{
		RoutingPreferences routing = nearby ? query.Routing : query.Routing with { AlternativeStops = false };
		Location[] places = [query.From, .. query.Stopovers.Select(stop => stop.Place), query.To];

		return [.. places.Zip(places.Skip(1), (from, to) => query with { From = from, To = to, Stopovers = [], Routing = routing })];
	}

	/// <summary>
	/// Journeys through all stopovers of <paramref name="query"/>, put together with <paramref name="search"/> (one
	/// provider's ordinary search). The section that the asked time fixes is searched first (the first one when leaving at a
	/// time, the last one when arriving by one), over most of an hour at once: a rare line later on makes one journey out of
	/// many. Then section by section what goes on from the journeys found so far; a few are asked for at the same time, and
	/// the answer of one usually serves its neighbours too. An empty result names the section without a connection.
	/// <paramref name="nearby"/> also takes the stops around a stopover, for one that nothing serves.
	/// </summary>
	public static async Task<JourneyResult> ComposeAsync(
		Func<JourneyQuery, CancellationToken, Task<JourneyResult>> search,
		JourneyQuery query,
		bool nearby = false,
		CancellationToken cancellationToken = default)
	{
		bool arrival = query.SearchMode == JourneySearchMode.Arrival;
		JourneyQuery[] sections = Sections(query, nearby);
		int at = arrival ? sections.Length - 1 : 0;
		int searches = Starts;

		JourneyResult[] opening =
			await Task.WhenAll(Enumerable.Range(0, Starts).Select(i =>
				search(sections[at] with { DateTime = query.DateTime + (arrival ? -i : i) * StartStep }, cancellationToken))).ConfigureAwait(false);

		JourneyResult answer = Array.Find(opening, found => !found.IsSuccessful) ?? opening[0];

		// The parts found so far, in travel order. A provider may answer "arrive by" with a journey that arrives just after.
		IEnumerable<Journey> anchors =
			opening.SelectMany(Timed).Where(part => !arrival || JourneyWindow.PlannedEnd(part) <= query.DateTime);

		List<Journey[]> chains =
			WithoutDetours([.. JourneyWindow.Shape(anchors, query.SearchMode, Candidates).Select(part => (Journey[])[part])]);

		for (int done = 1; done < sections.Length && chains.Count > 0; done++)
		{
			at += arrival ? -1 : 1;

			int stay = query.Stopovers[arrival ? at : at - 1].Minutes;
			Journey[][] ways = [.. arrival ? Enumerable.Reverse(chains) : chains];
			JourneyResult?[] answers = new JourneyResult?[ways.Length];

			int stride = Math.Max(2, (ways.Length + AtOnce - 1) / AtOnce);

			foreach (int step in (int[])[stride, 1])
			{
				int[] open = [.. Enumerable.Range(0, ways.Length).Where(i => i % step == 0 && answers[i] is null && Next(i) is null)];

				await Task.WhenAll(open.Select(AskAsync)).ConfigureAwait(false);

				searches += open.Length;
			}

			answer = Array.Find(answers, found => found is { IsSuccessful: false }) ?? answers[0]!;

			List<Journey[]> longer = [];

			for (int i = 0; i < ways.Length; i++)
			{
				if (Next(i) is { } next) longer.Add(arrival ? [next, .. ways[i]] : [.. ways[i], next]);
			}

			chains = WithoutDetours(longer);

			Journey Beside(int i) => arrival ? ways[i][0] : ways[i][^1];

			// Only its own answer and those of the journeys before it: a later one leaves out what goes in between.
			Journey? Next(int i) =>
				Nearest(answers.Take(i + 1).OfType<JourneyResult>().SelectMany(Timed), Beside(i), stay, arrival);

			async Task AskAsync(int i) =>
				answers[i] = await search(NextTo(sections[at], Beside(i), stay, arrival), cancellationToken).ConfigureAwait(false);
		}

		if (chains.Count == 0)
		{
			DiagnosticLog.Write($"[Via] nothing found {sections[at].From.Name} > {sections[at].To.Name} ({answer.Outcome}, {searches} searches)");

			return answer.IsSuccessful
				? new JourneyResult { Outcome = JourneyOutcome.Empty, Gap = (sections[at].From, sections[at].To) }
				: answer;
		}

		List<Journey> found =
			JourneyWindow.Order(chains.Select(parts => Join(parts, query.Stopovers)).DistinctBy(JourneyWindow.IdentityOf), query.SearchMode);

		DiagnosticLog.Write($"[Via] {found.Count} journey(s) through {string.Join(", ", query.Stopovers.Select(stop => stop.Place.Name))} from {searches} searches");

		return JourneyResult.Success(found);
	}

	/// <summary>
	/// The joined journey with part <paramref name="index"/> replaced. The parts after and before it stay as long as they
	/// still fit and are searched again from there on when they do not. Null when one of them finds nothing.
	/// </summary>
	public static async Task<Journey?> ReplaceAsync(
		Func<JourneyQuery, CancellationToken, Task<JourneyResult>> search, JourneyQuery query,
		Journey journey, int index, Journey part, CancellationToken cancellationToken = default)
	{
		if (journey.Parts is not { } old) return null;

		JourneyQuery[] sections = Sections(query);
		Stopover[] stops = [.. journey.Stays.Select(stay => stay.Stop)];
		Journey[] parts = [.. old];
		parts[index] = part;

		for (int i = index + 1; i < parts.Length && !Fits(parts[i - 1], parts[i], stops[i - 1].Minutes); i++)
		{
			if (await FindAsync(i, parts[i - 1], stops[i - 1].Minutes, arrival: false).ConfigureAwait(false) is not { } next) return null;

			parts[i] = next;
		}

		for (int i = index - 1; i >= 0 && !Fits(parts[i], parts[i + 1], stops[i].Minutes); i--)
		{
			if (await FindAsync(i, parts[i + 1], stops[i].Minutes, arrival: true).ConfigureAwait(false) is not { } next) return null;

			parts[i] = next;
		}

		return Join(parts, stops);

		async Task<Journey?> FindAsync(int section, Journey beside, int stay, bool arrival) =>
			Nearest(Timed(await search(NextTo(sections[section], beside, stay, arrival), cancellationToken).ConfigureAwait(false)),
				beside, stay, arrival);
	}

	/// <summary>
	/// The part a leg of the joined journey belongs to and its index there. A ride that stays on board through a stopover
	/// belongs to two parts: <paramref name="last"/> picks the later one.
	/// </summary>
	public static (int Part, int Leg) Locate(Journey journey, int leg, bool last)
	{
		(int Part, int Leg) found = (0, leg);
		int start = 0;

		for (int i = 0; i < (journey.Parts?.Count ?? 0); i++)
		{
			start -= i > 0 && journey.Stays[i - 1].AfterLeg is null ? 1 : 0;

			if (leg >= start && leg < start + journey.Parts![i].Legs.Count)
			{
				found = (i, leg - start);

				if (!last) break;
			}

			start += journey.Parts![i].Legs.Count;
		}

		return found;
	}

	/// <summary>One journey out of its parts, with the stopovers between them.</summary>
	public static Journey Join(IReadOnlyList<Journey> parts, IReadOnlyList<Stopover> stops)
	{
		List<JourneySegment> segments = [JourneySegment.Of(parts[0])];
		List<JourneyStay> stays = [];
		int legs = parts[0].Legs.Count;

		for (int i = 1; i < parts.Count; i++)
		{
			JourneySegment next = JourneySegment.Of(parts[i]);

			if (stops[i - 1].Minutes <= 1 && StaysOnBoard(parts[i - 1], parts[i]))
			{
				// The same vehicle goes on: one ride, and the stopover is a stop of it.
				JourneySegment open = segments[^1];
				int shift = open.Legs.Count - 1;

				segments[^1] = new(
					[.. open.Legs.SkipLast(1), Through(open.Legs[^1], next.Legs[0]), .. next.Legs.Skip(1)],
					[.. open.Transfers, .. next.Transfers.Select(transfer =>
						JourneySplice.Reindex(transfer, transfer.PreviousLegIndex + shift, transfer.NextLegIndex + shift))]);

				stays.Add(new(stops[i - 1], null));
				legs--;
			}
			else
			{
				stays.Add(new(stops[i - 1], legs - 1));
				segments.Add(next);
			}

			legs += next.Legs.Count;
		}

		return JourneySplice.Assemble(parts[0], segments, notices: [.. parts.SelectMany(part => part.Notices).Distinct()],
			destination: parts[^1].Destination ?? parts[^1].To, parts: parts, stays: stays) with
		{
			// One ticket for the whole is the ticket of the journey, on the cards too.
			Fares = JoinedTickets.Of(parts, part => part.Fares) is [{ } ticket] ? ticket.Fares : []
		};
	}

	/// <summary>
	/// The journey cut where the passenger really stops: one journey per stretch (its legs are the very ones of the whole)
	/// and the stopover after it. A change of vehicle at a stopover without a stay is a change like any other and cuts
	/// nothing. A journey in one piece is its own only stretch.
	/// </summary>
	public static IReadOnlyList<(Journey Stretch, JourneyStay? After)> Stretches(Journey journey)
	{
		if (journey.Parts is not { } parts) return [(journey, null)];

		List<(Journey, JourneyStay?)> stretches = [];
		int part = 0;
		int leg = 0;

		for (int i = 0; i < parts.Count; i++)
		{
			JourneyStay? stay = i < journey.Stays.Count ? journey.Stays[i] : null;

			if (stay is not null && !Stops(stay)) continue;

			Journey stretch =
				part == i ? parts[i] : Join([.. parts.Skip(part).Take(i + 1 - part)], [.. journey.Stays.Skip(part).Take(i - part).Select(held => held.Stop)]);

			int end = stay?.AfterLeg + 1 ?? journey.Legs.Count;

			stretches.Add((stretch with { Legs = [.. journey.Legs.Take(end).Skip(leg)] }, stay));
			part = i + 1;
			leg = end;
		}

		return stretches;

		bool Stops(JourneyStay stay) =>
			stay.AfterLeg is { } last
			&& (stay.Stop.Minutes > 1
				|| last + 1 >= journey.Legs.Count
				|| !journey.Legs[last].IsRide
				|| !journey.Legs[last + 1].IsRide
				|| !Station.Same(journey.Legs[last].To, journey.Legs[last + 1].From));
	}

	/// <summary>Two rides in a row on the same vehicle as one.</summary>
	private static JourneyLeg Through(JourneyLeg first, JourneyLeg second) =>
		first with
		{
			To = second.To,
			ScheduledArrival = second.ScheduledArrival,
			RealtimeArrival = second.RealtimeArrival,
			ArrivalPlatform = second.ArrivalPlatform,
			ArrivalPlatformKind = second.ArrivalPlatformKind,
			IsCancelled = first.IsCancelled || second.IsCancelled,
			Path = [.. first.Path, .. second.Path],
			Notices = [.. first.Notices.Union(second.Notices)],
			Stops =
				first.Stops.Count == 0 || second.Stops.Count == 0
					? []
					: [.. first.Stops.SkipLast(1),
						first.Stops[^1] with
						{
							ScheduledDeparture = second.Stops[0].ScheduledDeparture,
							RealtimeDeparture = second.Stops[0].RealtimeDeparture
						},
						.. second.Stops.Skip(1)]
		};

	/// <summary>The second part goes on in the vehicle the first one arrives with.</summary>
	private static bool StaysOnBoard(Journey before, Journey after) =>
		before.Legs[^1] is { IsRide: true } last
		&& after.Legs[0] is { IsRide: true } first
		&& before.EgressDuration + after.AccessDuration == TimeSpan.Zero
		&& LegAlternatives.SameService(last, first)
		&& LegAlternatives.SameStop(last.To, first.From)
		&& (last.Vehicle?.StatelessId is not { Length: > 0 } one || first.Vehicle?.StatelessId is not { Length: > 0 } other || one == other)
		&& JourneyWindow.PlannedStart(after) - JourneyWindow.PlannedEnd(before) is { } halt
		&& halt >= TimeSpan.Zero && halt <= LongestHalt;

	/// <summary>The second part leaves after the first one arrived and the stay is over (a minute at least, unless one stays on board).</summary>
	private static bool Fits(Journey before, Journey after, int minutes) =>
		JourneyWindow.PlannedStart(after) - JourneyWindow.PlannedEnd(before) >= TimeSpan.FromMinutes(Math.Max(1, minutes)) - LegAlternatives.Tolerance
		|| (minutes <= 1 && StaysOnBoard(before, after));

	/// <summary>
	/// The part that goes on first behind <paramref name="beside"/> - or, for an arrival, sets out last before it. Without
	/// a stay, riding on through the stopover beats turning back there while it costs little time.
	/// </summary>
	private static Journey? Nearest(IEnumerable<Journey> pool, Journey beside, int minutes, bool arrival) =>
		arrival
			? pool.Where(part => Fits(part, beside, minutes))
				.OrderByDescending(part => JourneyWindow.PlannedStart(part) - Detour(part, beside, minutes)).ThenBy(JourneyWindow.PlannedEnd).FirstOrDefault()
			: pool.Where(part => Fits(beside, part, minutes))
				.OrderBy(part => JourneyWindow.PlannedEnd(part) + Detour(beside, part, minutes)).ThenByDescending(JourneyWindow.PlannedStart).FirstOrDefault();

	/// <summary>What the second part has to be faster by: nothing, unless it goes back to a stop the first one just came from.</summary>
	private static TimeSpan Detour(Journey before, Journey after, int minutes)
	{
		return minutes <= 1
			&& before.Legs[^1] is { IsRide: true } came
			&& after.Legs[0] is { IsRide: true } goes
			&& StopsOf(goes).Skip(1).Any(stop => StopsOf(came).SkipLast(1).Any(passed => LegAlternatives.SameStop(passed, stop)))
				? TurningBack
				: TimeSpan.Zero;

		static IEnumerable<Station> StopsOf(JourneyLeg ride) =>
			ride.Stops.Count > 0 ? ride.Stops.Select(stop => stop.Station) : [ride.From, ride.To];
	}

	/// <summary>The query of a section, timed to the part next to it. Without a stay it starts in the very minute, to find the same vehicle.</summary>
	private static JourneyQuery NextTo(JourneyQuery section, Journey beside, int minutes, bool arrival)
	{
		TimeSpan stay = TimeSpan.FromMinutes(minutes > 1 ? minutes : 0);

		return arrival
			? section with { SearchMode = JourneySearchMode.Arrival, DateTime = JourneyWindow.PlannedStart(beside)!.Value - stay }
			: section with { SearchMode = JourneySearchMode.Departure, DateTime = JourneyWindow.PlannedEnd(beside)!.Value + stay };
	}

	private static IEnumerable<Journey> Timed(JourneyResult answer) =>
		answer.Journeys.Where(part => JourneyWindow.PlannedStart(part) is not null && JourneyWindow.PlannedEnd(part) is not null);

	/// <summary>In order of departure, without those that leave earlier than another one and arrive no earlier (or arrive later and leave no later).</summary>
	private static List<Journey[]> WithoutDetours(List<Journey[]> chains)
	{
		return [.. chains.Where(chain => !chains.Exists(other => Beats(other, chain))).OrderBy(chain => JourneyWindow.PlannedStart(chain[0]))];

		static bool Beats(Journey[] one, Journey[] other)
		{
			DateTimeOffset? start = JourneyWindow.PlannedStart(one[0]);
			DateTimeOffset? end = JourneyWindow.PlannedEnd(one[^1]);
			DateTimeOffset? otherStart = JourneyWindow.PlannedStart(other[0]);
			DateTimeOffset? otherEnd = JourneyWindow.PlannedEnd(other[^1]);

			return start >= otherStart && end <= otherEnd && (start != otherStart || end != otherEnd);
		}
	}

	private static bool SamePlace(Location a, Location b) => LegAlternatives.SameStop(a.ToStation(), b.ToStation());

	private static bool Matches(Station? station, Location via)
	{
		if (station is null) return false;

		if (!string.IsNullOrWhiteSpace(station.Id)
			&& string.Equals(station.Id, via.Id, StringComparison.Ordinal)
			&& (string.IsNullOrWhiteSpace(station.ProviderId)
				|| string.IsNullOrWhiteSpace(via.ProviderId)
				|| string.Equals(station.ProviderId, via.ProviderId, StringComparison.OrdinalIgnoreCase)))
		{
			return true;
		}

		if (string.Equals(
				JourneyIdentity.Normalize(station.Name),
				JourneyIdentity.Normalize(via.Name),
				StringComparison.Ordinal)
			&& (string.IsNullOrWhiteSpace(station.Place)
				|| string.IsNullOrWhiteSpace(via.Place)
				|| string.Equals(JourneyIdentity.Normalize(station.Place),
					JourneyIdentity.Normalize(via.Place), StringComparison.Ordinal)))
		{
			return true;
		}

		return station.Latitude is { } la
			&& station.Longitude is { } lo
			&& via.Latitude is { } vla
			&& via.Longitude is { } vlo
			&& GeoMath.DistanceMeters(la, lo, vla, vlo) <= SameStopMeters;
	}
}
