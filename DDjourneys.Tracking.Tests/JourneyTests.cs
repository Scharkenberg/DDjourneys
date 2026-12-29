using DDjourneys.Core.Models;
using DDjourneys.Core.Providers.Abstractions;
using DDjourneys.Core.Services;
using DDjourneys.Support;

namespace DDjourneys.Tracking.Tests;

/// <summary>Journeys through several stopovers, put together from one search per section of a synthetic timetable.</summary>
public sealed class StopoverTests
{
	private static readonly DateTimeOffset Day = new(2026, 10, 5, 0, 0, 0, TimeSpan.FromHours(2));

	private static readonly Location A = Place("a");
	private static readonly Location B = Place("b");
	private static readonly Location C = Place("c");
	private static readonly Location D = Place("d");

	[Fact]
	public async Task Each_section_starts_after_the_stay_at_its_stopover()
	{
		var timetable = new Timetable();

		JourneyResult result = await Compose(timetable, Query(A, D, new(B, 30), new(C)));

		Journey first = result.Journeys[0];

		Assert.Equal([At(8, 0), At(9, 0), At(9, 30)], first.Legs.Select(leg => leg.ScheduledDeparture!.Value));
		Assert.Equal([0, 1], first.Stays.Select(stay => stay.AfterLeg!.Value));
		Assert.Equal(["a", "d"], [first.From.Id, first.To.Id]);
		Assert.Equal(3, first.Parts!.Count);
		Assert.Equal(2, first.TransferCount);
		Assert.All(timetable.Asked, query => Assert.Empty(query.Stopovers));
	}

	[Fact]
	public async Task Arriving_by_a_time_is_planned_from_the_end()
	{
		var timetable = new Timetable();

		JourneyResult result = await Compose(timetable, Query(A, C, new Stopover(B, 30)) with { SearchMode = JourneySearchMode.Arrival, DateTime = At(12, 0) });

		Journey last = result.Journeys.MaxBy(journey => journey.Legs[0].ScheduledDeparture)!;

		Assert.Equal(("b", "c"), (timetable.Asked[0].From.Id, timetable.Asked[0].To.Id));
		Assert.Equal([At(10, 30), At(11, 30)], last.Legs.Select(leg => leg.ScheduledDeparture!.Value));
	}

	[Fact]
	public async Task Nothing_arrives_after_the_time_asked_for()
	{
		JourneyQuery query = Query(A, C, new Stopover(B)) with { SearchMode = JourneySearchMode.Arrival, DateTime = At(12, 0) };

		JourneyResult result = await Compose(new Timetable(late: true), query);

		Assert.NotEmpty(result.Journeys);
		Assert.All(result.Journeys, journey => Assert.True(journey.Arrival <= At(12, 0)));
	}

	/// <summary>Searches that run side by side must not leave a gap: each journey goes on with the very next ride.</summary>
	[Fact]
	public async Task Every_journey_goes_on_with_the_next_ride()
	{
		JourneyResult result = await Compose(new Timetable(answers: 1), Query(A, D, new(B), new(C)) with { MaxResults = 5 });

		Assert.True(result.Journeys.Count >= 4);
		Assert.All(result.Journeys, journey => Assert.Equal(TimeSpan.FromMinutes(80), journey.Arrival - journey.Departure));
	}

	/// <summary>A tram every three minutes to a bus every half hour: one search gives several buses, each with the last tram for it.</summary>
	[Fact]
	public async Task A_rare_line_later_on_still_gives_several_journeys()
	{
		JourneyResult result = await Compose(new Timetable(minutes: 3), Query(A, C, new Stopover(B)));

		Assert.True(result.Journeys.Count > 1);
		Assert.All(result.Journeys.SkipLast(1), journey => Assert.True(journey.Legs[1].ScheduledDeparture - journey.Legs[0].ScheduledArrival < TimeSpan.FromMinutes(5)));
	}

	[Fact]
	public async Task One_answer_serves_as_many_journeys_as_it_can()
	{
		var timetable = new Timetable();

		JourneyResult result = await Compose(timetable, Query(A, D, new(B), new(C)));

		Assert.True(result.Journeys.Count > 1);
		Assert.True(timetable.Asked.Count(query => query.From.Id != "a") <= 6, $"{timetable.Asked.Count} searches");
	}

	[Fact]
	public async Task A_section_without_a_connection_is_named()
	{
		var timetable = new Timetable("b>c");

		JourneyResult result = await Compose(timetable, Query(A, D, new(B), new(C)));

		Assert.Equal(JourneyOutcome.Empty, result.Outcome);
		Assert.Equal(("b", "c"), (result.Gap!.Value.From.Id, result.Gap.Value.To.Id));
		Assert.Equal(timetable.Asked.Count, timetable.Asked.DistinctBy(query => (query.From.Id, query.DateTime)).Count());
	}

	[Fact]
	public async Task A_round_trip_is_joined_and_never_asked_as_one()
	{
		var timetable = new Timetable();

		JourneyResult result = await new JourneyService([timetable]).SearchFirstAsync(Query(A, A, new Stopover(B, 45)), TestContext.Current.CancellationToken);

		Assert.NotEmpty(result.Journeys);
		Assert.All(timetable.Asked, query => Assert.NotEqual(query.From.Id, query.To.Id));
		Assert.All(result.Journeys, journey => Assert.Equal(("a", "a"), (journey.From.Id, journey.To.Id)));
	}

	[Fact]
	public void The_same_vehicle_going_on_is_one_ride_and_no_change()
	{
		Journey joined = ViaRouting.Join([Trip(A, B, 8, 0, "11"), Trip(B, C, 8, 20, "11"), Trip(C, D, 9, 0, "5")], [new(B), new(C, 30)]);

		Assert.Equal(2, joined.Legs.Count);
		Assert.Equal(("a", "c"), (joined.Legs[0].From.Id, joined.Legs[0].To.Id));
		Assert.Null(joined.Stays[0].AfterLeg);
		Assert.Equal(0, joined.Stays[1].AfterLeg);

		var stretches = ViaRouting.Stretches(joined);

		Assert.Equal(2, stretches.Count);
		Assert.Same(joined.Legs[0], Assert.Single(stretches[0].Stretch.Legs));
		Assert.Same(joined.Legs[1], Assert.Single(stretches[1].Stretch.Legs));
		Assert.Equal("c", stretches[0].After!.Stop.Place.Id);
		Assert.Null(stretches[1].After);

		// The ride belongs to both parts: an earlier one is looked for in the later part, a later one in the first.
		Assert.Equal((0, 0), ViaRouting.Locate(joined, 0, last: false));
		Assert.Equal((1, 0), ViaRouting.Locate(joined, 0, last: true));
		Assert.Equal((2, 0), ViaRouting.Locate(joined, 1, last: false));
	}

	/// <summary>Without a stay the stopover is where one changes, nothing more: the journey is not cut there.</summary>
	[Theory]
	[InlineData(1, 1)]
	[InlineData(30, 2)]
	public void Only_a_stay_cuts_the_journey(int minutes, int stretches)
	{
		Journey joined = ViaRouting.Join([Trip(A, B, 8, 0), Trip(B, C, 9, 0)], [new(B, minutes)]);

		Assert.Equal(stretches, ViaRouting.Stretches(joined).Count);
		Assert.Equal(1, joined.TransferCount);
	}

	[Fact]
	public void A_stopover_on_the_way_is_told_from_one_where_one_changes()
	{
		Journey ride = Trip(A, C, 8, 0);
		StopTime[] calls = [.. new[] { A, B, C }.Select(place => new StopTime { Station = place.ToStation() })];
		Journey journey = ride with { Legs = [ride.Legs[0] with { Stops = calls }] };

		Assert.Same(calls[1], Assert.Single(ViaRouting.PassedStops(journey, [new(B), new(C), new(D)])));
	}

	[Fact]
	public void A_stay_gets_off_even_when_the_vehicle_goes_on() =>
		Assert.Equal(2, ViaRouting.Join([Trip(A, B, 8, 0, "11"), Trip(B, C, 8, 20, "11")], [new(B, 5)]).Legs.Count);

	[Fact]
	public void Stopovers_that_are_none_are_left_out()
	{
		JourneyQuery query = ViaRouting.Normalize(Query(A, C, new(A), new(B, 5), new(B, 20), new(C)));

		Stopover only = Assert.Single(query.Stopovers);

		Assert.Equal(("b", 20), (only.Place.Id, only.Minutes));
		Assert.Equal("b", query.Via!.Id);
		Assert.Empty(ViaRouting.Normalize(Query(A, A, new Stopover(A))).Stopovers);
	}

	[Fact]
	public async Task A_later_ride_moves_the_sections_behind_it_only_when_they_no_longer_fit()
	{
		var timetable = new Timetable();
		JourneyQuery query = Query(A, D, new(B), new(C));

		Journey journey = ViaRouting.Join([Trip(A, B, 8, 0), Trip(B, C, 8, 30), Trip(C, D, 10, 0)], [new(B), new(C)]);

		Journey? moved = await ViaRouting.ReplaceAsync(timetable.SearchAsync, query, journey, 0, Trip(A, B, 8, 30), TestContext.Current.CancellationToken);

		Assert.Equal([At(8, 30), At(9, 0), At(10, 0)], moved!.Legs.Select(leg => leg.ScheduledDeparture!.Value));
		Assert.Single(timetable.Asked);
		Assert.Same(journey.Parts![2], moved.Parts![2]);
	}

	/// <summary>The stop before the stopover is not the stopover; only one that nothing serves may be reached from around it.</summary>
	[Fact]
	public async Task Stops_around_a_stopover_count_only_when_nothing_serves_it()
	{
		var served = new Timetable();
		var unserved = new Timetable("b>c");

		await new JourneyService([served]).SearchFirstAsync(Query(A, D, new(B), new(C)), TestContext.Current.CancellationToken);
		await new JourneyService([unserved]).SearchFirstAsync(Query(A, D, new(B), new(C)), TestContext.Current.CancellationToken);

		Assert.All(served.Asked, query => Assert.False(query.Routing.AlternativeStops));
		Assert.Contains(unserved.Asked, query => query.Routing.AlternativeStops);
	}

	/// <summary>Back with the next tram is five minutes faster than riding on, yet nobody wants that without a stay.</summary>
	[Theory]
	[InlineData(1, "on")]
	[InlineData(5, "back")]
	public async Task Riding_on_beats_turning_back_where_nobody_stays(int stay, string line)
	{
		JourneyResult result = await ViaRouting.ComposeAsync(Search, Query(A, D, new Stopover(B, stay)), cancellationToken: TestContext.Current.CancellationToken);

		Assert.NotEmpty(result.Journeys);
		Assert.All(result.Journeys, journey => Assert.Equal(line, journey.Legs[1].Line!.Name));

		static Task<JourneyResult> Search(JourneyQuery query, CancellationToken token) =>
			Task.FromResult(JourneyResult.Success(query.From.Id == "a"
				? [Trip(A, B, 8, 0)]
				: [Join(Trip(B, A, 8, 25, "back"), Trip(A, D, 8, 45)), Trip(B, D, At(8, 50), "on")]));

		static Journey Join(Journey first, Journey second) => first with { Legs = [.. first.Legs, .. second.Legs], To = second.To };
	}

	[Fact]
	public void One_ticket_lasts_over_a_stopover_within_the_hour()
	{
		Journey joined = ViaRouting.Join([Priced(Trip(A, B, 8, 0)), Priced(Trip(B, C, 8, 30))], [new(B)]);

		Assert.Equal([3.60m, 9.50m], joined.Fares.Select(fare => fare.Price!.Value));
	}

	[Theory]
	[InlineData("d", 9, 0, "Dresden", 2)]             // 80 minutes in one zone
	[InlineData("d", 9, 0, "Dresden, Radebeul", 1)]   // the wider ticket lasts 90
	[InlineData("d", 8, 30, "Radebeul", 2)]           // neither ticket covers both
	[InlineData("a", 8, 30, "Dresden", 2)]            // back to the start is no single ride
	public void A_second_ticket_only_where_the_first_does_not_reach(string to, int hour, int minute, string zones, int count)
	{
		Journey[] parts = [Priced(Trip(A, B, 8, 0)), Priced(Trip(B, Place(to), hour, minute), zones)];

		IReadOnlyList<JoinedTicket> tickets = JoinedTickets.Of(parts, part => part.Fares);

		Assert.Equal(count, tickets.Count);
		Assert.Equal(count == 1, ViaRouting.Join(parts, [new(B)]).Fares.Count > 0);
		Assert.Equal(zones != "Radebeul", JoinedTickets.Day(tickets) is not null);
	}

	private static Journey Priced(Journey journey, string zones = "Dresden") =>
		journey with
		{
			Fares =
			[
				new JourneyFare { Name = "Einzelfahrt", Kind = FareKind.Single, Price = 3.60m, Zones = zones },
				new JourneyFare { Name = "Tageskarte", Kind = FareKind.Day, Price = 9.50m, Zones = zones }
			]
		};

	/// <summary>The bike to the stop is no part of its own: a swapped ride keeps it, moved along with the ride.</summary>
	[Fact]
	public async Task A_later_ride_keeps_the_bike_in_front()
	{
		JourneyLeg bike = new() { Mode = TransitMode.Bike, From = D.ToStation(), To = A.ToStation(), ScheduledDeparture = At(7, 0), ScheduledArrival = At(7, 10) };
		Journey journey = BikeFeeder.InFront(bike, Trip(A, B, 8, 0));

		JourneyResult later = await new JourneyService([new Timetable()])
			.GetLegAlternativeAsync(Query(D, B), journey, 1, previous: false, TestContext.Current.CancellationToken);

		Journey moved = Assert.Single(later.Journeys);

		Assert.Null(journey.Parts);
		Assert.Equal([TransitMode.Bike, TransitMode.Tram], moved.Legs.Select(leg => leg.Mode));
		Assert.Equal((At(8, 18), At(8, 28), At(8, 30)), (moved.Legs[0].ScheduledDeparture, moved.Legs[0].ScheduledArrival, moved.Legs[1].ScheduledDeparture));
	}

	/// <summary>The bike reaches the station behind the nearest stops; of two boarding stops the better journeys stay.</summary>
	[Theory]
	[InlineData("a>b", "s")]
	[InlineData(null, "a")]
	public async Task The_bike_also_goes_to_the_station(string? closed, string boarding)
	{
		Location home = new() { Name = "Home", Kind = PlaceKind.Address, Latitude = 51, Longitude = 13.7 };
		NearbyStop[] stops =
			[.. Enumerable.Range(0, 7).Select(i => new NearbyStop
			{
				Stop = new() { Id = i == 6 ? "s" : "a", Name = i == 6 ? "Bahnhof S" : $"Stop {i}", Kind = PlaceKind.Stop, Latitude = 51 + (i * 0.003), Longitude = 13.7 },
				DistanceMeters = i * 330
			})];

		BikeFeederResult result = await BikeFeeder.ComposeAsync(new Timetable(closed).SearchAsync,
			(_, _, _, _) => Task.FromResult<IReadOnlyList<NearbyStop>>(stops),
			(_, _, latitude, _, _) => Task.FromResult<BikeRoute?>(new(0, TimeSpan.FromMinutes((latitude - 51) * 700), 0, 0, [])),
			Query(home, B) with { Routing = new() { BikeFeeder = true } }, TestContext.Current.CancellationToken);

		Assert.NotEmpty(result.Journeys);
		Assert.All(result.Journeys, journey => Assert.Equal(boarding, journey.Legs[1].From.Id));
	}

	private static Task<JourneyResult> Compose(Timetable timetable, JourneyQuery query) =>
		ViaRouting.ComposeAsync(timetable.SearchAsync, query, cancellationToken: TestContext.Current.CancellationToken);

	private static JourneyQuery Query(Location from, Location to, params Stopover[] stops) =>
		new() { From = from, To = to, Stopovers = stops, DateTime = At(8, 0), MaxResults = 3 };

	private static DateTimeOffset At(int hour, int minute) => Day.AddHours(hour).AddMinutes(minute);

	private static Location Place(string id) => new() { Id = id, Name = $"Stop {id}", Kind = PlaceKind.Stop };

	/// <summary>One ride of twenty minutes.</summary>
	private static Journey Trip(Location from, Location to, int hour, int minute, string? line = null) =>
		Trip(from, to, At(hour, minute), line);

	private static Journey Trip(Location from, Location to, DateTimeOffset start, string? line = null) =>
		new()
		{
			From = from.ToStation(),
			To = to.ToStation(),
			Legs =
			[
				new JourneyLeg
				{
					Mode = TransitMode.Tram,
					From = from.ToStation(),
					To = to.ToStation(),
					Line = new TransitLine { Name = line ?? $"{from.Id}{to.Id}", Mode = TransitMode.Tram },
					ScheduledDeparture = start,
					ScheduledArrival = start.AddMinutes(20)
				}
			]
		};

	/// <summary>
	/// Between any two places a ride every half hour, twenty minutes long, each pair with a line of its own. An answer has
	/// four of them from the start on and <paramref name="answers"/> elsewhere; a <paramref name="late"/> one overruns, and
	/// from the start on they run every <paramref name="minutes"/>.
	/// </summary>
	private sealed class Timetable(string? closed = null, bool late = false, int answers = 4, int minutes = 30) : IJourneyProvider
	{
		public List<JourneyQuery> Asked { get; } = [];

		public Task<JourneyResult> SearchAsync(JourneyQuery query, CancellationToken cancellationToken = default)
		{
			Asked.Add(query);

			if ($"{query.From.Id}>{query.To.Id}" == closed) return Task.FromResult(JourneyResult.Success([]));

			int every = query.From.Id == "a" ? minutes : 30;

			DateTimeOffset[] all = [.. Enumerable.Range(0, 1200 / every).Select(i => At(4, 0).AddMinutes(i * every))];

			DateTimeOffset[] starts =
				query.SearchMode == JourneySearchMode.Arrival
					? [.. all.Where(start => start.AddMinutes(late ? -10 : 20) <= query.DateTime).TakeLast(answers)]
					: [.. all.Where(start => start >= query.DateTime).Take(query.From.Id == "a" ? 4 : answers)];

			return Task.FromResult(JourneyResult.Success([.. starts.Select(start => Trip(query.From, query.To, start))]));
		}
	}
}

/// <summary>Swapping one ride, and a stopover for any start and destination, against a synthetic timetable.</summary>
public sealed class LegAlternativesAndViaTests
{
	private static readonly DateTimeOffset Day = new(2026, 10, 5, 0, 0, 0, TimeSpan.FromHours(2));

	private static readonly Station A = Stop("1", "Alpha");
	private static readonly Station B = Stop("2", "Beta");
	private static readonly Station C = Stop("3", "Gamma");

	[Fact]
	public void The_provider_s_answer_counts_only_when_the_ride_moved_to_the_wanted_side()
	{
		Journey original = Trip(Ride(A, B, "11", 10, 0, 20), Ride(B, C, "61", 10, 30, 15));

		Journey unchanged = Trip(Ride(A, B, "11", 10, 0, 20), Ride(B, C, "61", 10, 30, 15));
		Journey later = Trip(Ride(A, B, "11", 10, 10, 20), Ride(B, C, "61", 10, 40, 15));
		Journey muchLater = Trip(Ride(A, B, "11", 10, 30, 20), Ride(B, C, "61", 10, 50, 15));

		Assert.Null(LegAlternatives.Pick(original, 0, previous: false, [unchanged]));
		Assert.Same(later, LegAlternatives.Pick(original, 0, previous: false, [muchLater, later, unchanged]));
		Assert.Null(LegAlternatives.Pick(original, 0, previous: true, [later, muchLater]));
	}

	[Fact]
	public async Task A_later_ride_that_misses_the_next_connection_plans_the_rest_again()
	{
		Journey original = Trip(Ride(A, B, "11", 10, 0, 20), Ride(B, C, "61", 10, 30, 15));

		async Task<JourneyResult> Search(JourneyQuery query, CancellationToken token)
		{
			await Task.Yield();

			if (query.From.Id == "1" && query.To.Id == "2")
			{
				return JourneyResult.Success([Trip(Ride(A, B, "11", 10, 10, 20)), Trip(Ride(A, B, "11", 10, 20, 20))]);
			}

			if (query.From.Id == "2" && query.To.Id == "3")
			{
				return JourneyResult.Success([Trip(Ride(B, C, "61", 10, 40, 15))]);
			}

			return JourneyResult.Success([]);
		}

		Journey? result =
			await LegAlternatives.ComposeAsync(Search, Query(), original, 0, previous: false, TestContext.Current.CancellationToken);

		Assert.NotNull(result);
		Assert.Equal(2, result.Legs.Count);
		Assert.Equal(Day.AddHours(10).AddMinutes(10), result.Legs[0].ScheduledDeparture);
		Assert.Equal(Day.AddHours(10).AddMinutes(40), result.Legs[1].ScheduledDeparture);
		Assert.Null(result.Context);
	}

	[Fact]
	public async Task A_later_ride_that_still_connects_keeps_the_rest_of_the_journey()
	{
		Journey original = Trip(Ride(A, B, "11", 10, 0, 10), Ride(B, C, "61", 10, 30, 15));
		JourneyLeg kept = original.Legs[1];

		Task<JourneyResult> Search(JourneyQuery query, CancellationToken token) =>
			Task.FromResult(JourneyResult.Success([Trip(Ride(A, B, "11", 10, 10, 10))]));

		Journey? result =
			await LegAlternatives.ComposeAsync(Search, Query(), original, 0, previous: false, TestContext.Current.CancellationToken);

		Assert.NotNull(result);
		Assert.Same(kept, result.Legs[1]);
		Assert.Equal(Day.AddHours(10).AddMinutes(10), result.Legs[0].ScheduledDeparture);
	}

	[Fact]
	public async Task Without_another_ride_there_is_no_alternative()
	{
		Journey original = Trip(Ride(A, B, "11", 10, 0, 20));

		Task<JourneyResult> Search(JourneyQuery query, CancellationToken token) =>
			Task.FromResult(JourneyResult.Success([Trip(Ride(A, B, "11", 10, 0, 20))]));

		Assert.Null(await LegAlternatives.ComposeAsync(Search, Query(), original, 0, previous: false, TestContext.Current.CancellationToken));
	}

	[Fact]
	public void A_journey_passes_a_stop_over_when_one_of_its_stops_is_that_place()
	{
		Journey journey = Trip(Ride(A, B, "11", 10, 0, 20), Ride(B, C, "61", 10, 30, 15));

		Assert.True(ViaRouting.Passes(journey, ToLocation(B)));
		Assert.False(ViaRouting.Passes(Trip(Ride(A, C, "5", 10, 0, 30)), ToLocation(B)));
	}

	[Fact]
	public async Task A_stop_over_is_built_from_two_searches()
	{
		Task<JourneyResult> Search(JourneyQuery query, CancellationToken token) =>
			Task.FromResult(
				query switch
				{
					{ From.Id: "1", To.Id: "2" } => JourneyResult.Success([Trip(Ride(A, B, "11", 10, 0, 20))]),
					{ From.Id: "2", To.Id: "3" } => JourneyResult.Success([Trip(Ride(B, C, "61", 10, 30, 15))]),
					_ => JourneyResult.Success([])
				});

		JourneyQuery query = Query(via: ToLocation(B));

		JourneyResult built = await ViaRouting.ComposeAsync(Search, query, cancellationToken: TestContext.Current.CancellationToken);

		Journey only = Assert.Single(built.Journeys);
		Assert.Equal(2, only.Legs.Count);
		Assert.True(ViaRouting.Passes(only, ToLocation(B)));
		Assert.Equal(C.Id, only.To.Id);
	}

	[Fact]
	public void Runs_of_a_journey_keep_their_transfers_when_cut_and_joined()
	{
		JourneyLeg first = Ride(A, B, "11", 10, 0, 10);
		JourneyLeg second = Ride(B, C, "61", 10, 30, 15);

		var journey = new Journey
		{
			Legs = [first, second],
			From = A,
			To = C,
			Transfers =
			[
				new JourneyTransfer { Location = A, PreviousLegIndex = null, NextLegIndex = 0, Duration = TimeSpan.FromMinutes(3) },
				new JourneyTransfer { Location = B, PreviousLegIndex = 0, NextLegIndex = 1, Duration = TimeSpan.FromMinutes(2) },
				new JourneyTransfer { Location = C, PreviousLegIndex = 1, NextLegIndex = null, Duration = TimeSpan.FromMinutes(4) }
			]
		};

		Journey joined = JourneySplice.Assemble(journey,
			[JourneySplice.Slice(journey, 0, 1), JourneySplice.Slice(journey, 1, 2)]);

		Assert.Equal(3, joined.Transfers.Count);
		Assert.Contains(joined.Transfers, item => item.PreviousLegIndex is null && item.NextLegIndex == 0);
		Assert.Contains(joined.Transfers, item => item.PreviousLegIndex == 0 && item.NextLegIndex == 1);
		Assert.Contains(joined.Transfers, item => item.PreviousLegIndex == 1 && item.NextLegIndex is null);
	}

	[Fact]
	public void A_transfer_at_the_stop_over_measures_the_gap_between_the_legs()
	{
		Journey journey = Trip(Ride(A, B, "11", 10, 0, 20), Ride(B, C, "61", 10, 26, 15));

		Assert.Equal(TimeSpan.FromMinutes(6), ViaRouting.DwellOf(journey, ToLocation(B)));
	}

	[Fact]
	public void A_stop_of_a_ride_measures_the_stop_s_own_dwell()
	{
		Journey journey =
			new()
			{
				Legs = [new JourneyLeg
				{
					Mode = TransitMode.Tram,
					From = A,
					To = C,
					Line = new TransitLine { Name = "5", Mode = TransitMode.Tram },
					ScheduledDeparture = Day.AddHours(10),
					ScheduledArrival = Day.AddHours(10).AddMinutes(30),
					Stops =
					[
						new StopTime { Station = A, ScheduledDeparture = Day.AddHours(10) },
						new StopTime { Station = B, ScheduledArrival = Day.AddHours(10).AddMinutes(12), ScheduledDeparture = Day.AddHours(10).AddMinutes(16) },
						new StopTime { Station = C, ScheduledArrival = Day.AddHours(10).AddMinutes(30) }]
				}],
				From = A,
				To = C
			};

		Assert.Equal(TimeSpan.FromMinutes(4), ViaRouting.DwellOf(journey, ToLocation(B)));
	}

	[Fact]
	public void A_pass_through_that_does_not_stop_has_no_dwell()
	{
		Journey journey =
			new()
			{
				Legs = [new JourneyLeg
				{
					Mode = TransitMode.Tram,
					From = A,
					To = C,
					Line = new TransitLine { Name = "5", Mode = TransitMode.Tram },
					ScheduledDeparture = Day.AddHours(10),
					ScheduledArrival = Day.AddHours(10).AddMinutes(30),
					Stops = [new StopTime { Station = B }]
				}],
				From = A,
				To = C
			};

		Assert.Equal(TimeSpan.Zero, ViaRouting.DwellOf(journey, ToLocation(B)));
	}

	[Fact]
	public void The_dwell_filter_starts_at_two_minutes_and_keeps_the_unmeasurable()
	{
		Journey staying = Trip(Ride(A, B, "11", 10, 0, 20), Ride(B, C, "61", 10, 30, 15));
		Journey passingThrough = Trip(Ride(A, B, "11", 10, 0, 20), Ride(B, C, "61", 10, 21, 15));
		Journey startingThere = Trip(Ride(B, C, "61", 10, 0, 15));

		Assert.True(ViaRouting.KeepsDwell(staying, ToLocation(B), 1));
		Assert.True(ViaRouting.KeepsDwell(staying, ToLocation(B), 0));
		Assert.True(ViaRouting.KeepsDwell(passingThrough, ToLocation(B), 1));
		Assert.False(ViaRouting.KeepsDwell(passingThrough, ToLocation(B), 3));
		Assert.True(ViaRouting.KeepsDwell(staying, ToLocation(B), 10));
		Assert.True(ViaRouting.KeepsDwell(startingThere, ToLocation(B), 30));
	}

	[Fact]
	public async Task The_two_search_fallback_fits_its_join_to_the_asked_stay()
	{
		DateTimeOffset askedForTail = default;

		Task<JourneyResult> Search(JourneyQuery query, CancellationToken token)
		{
			if (query.From.Id == "2" && query.To.Id == "3")
			{
				askedForTail = query.DateTime;
			}

			return Task.FromResult(
				query switch
				{
					{ From.Id: "1", To.Id: "2" } => JourneyResult.Success([Trip(Ride(A, B, "11", 10, 0, 20))]),
					{ From.Id: "2", To.Id: "3" } => JourneyResult.Success([Trip(Ride(B, C, "61", 10, 30, 15))]),
					_ => JourneyResult.Success([])
				});
		}

		JourneyQuery query =
			new()
			{
				From = ToLocation(A),
				To = ToLocation(C),
				Stopovers = [new(ToLocation(B), 5)],
				DateTime = Day.AddHours(10),
				MaxResults = 3
			};

		JourneyResult built = await ViaRouting.ComposeAsync(Search, query, cancellationToken: TestContext.Current.CancellationToken);

		Assert.NotEmpty(built.Journeys);
		Assert.Equal(Day.AddHours(10).AddMinutes(20).AddMinutes(5), askedForTail);
	}

	/// <summary>The next tram still reaches the bus, but not after the half hour one wanted to stay.</summary>
	[Fact]
	public async Task A_later_ride_keeps_the_stay_at_the_stopover()
	{
		Journey original = Trip(Ride(A, B, "11", 10, 0, 10), Ride(B, C, "61", 10, 45, 15));
		DateTimeOffset asked = default;

		Task<JourneyResult> Search(JourneyQuery query, CancellationToken token)
		{
			if (query.To.Id == "2") return Task.FromResult(JourneyResult.Success([Trip(Ride(A, B, "11", 10, 10, 10))]));

			asked = query.DateTime;

			return Task.FromResult(JourneyResult.Success([Trip(Ride(B, C, "61", 11, 0, 15))]));
		}

		JourneyQuery query = Query() with { Stopovers = [new(ToLocation(B), 30)] };
		Journey? result = await LegAlternatives.ComposeAsync(Search, query, original, 0, previous: false, TestContext.Current.CancellationToken);

		Assert.Equal(Day.AddHours(10).AddMinutes(50), asked);
		Assert.Equal(Day.AddHours(11), result!.Legs[1].ScheduledDeparture);
	}

	/// <summary>Another line between the same two stops takes another way: no alternative, the stopover lies on the old one.</summary>
	[Fact]
	public async Task A_later_ride_that_misses_the_stopover_is_no_alternative()
	{
		JourneyLeg ride = Ride(A, C, "11", 10, 0, 20) with { Stops = [new StopTime { Station = A }, new StopTime { Station = B }, new StopTime { Station = C }] };

		Task<JourneyResult> Search(JourneyQuery query, CancellationToken token) =>
			Task.FromResult(JourneyResult.Success([Trip(Ride(A, C, "5", 10, 10, 15))]));

		Assert.Null(await LegAlternatives.ComposeAsync(Search, Query(ToLocation(B)), Trip(ride), 0, previous: false, TestContext.Current.CancellationToken));
		Assert.NotNull(await LegAlternatives.ComposeAsync(Search, Query(), Trip(ride), 0, previous: false, TestContext.Current.CancellationToken));
	}

	[Fact]
	public void A_stopover_is_behind_after_the_ride_that_gets_there()
	{
		Journey journey = Trip(Ride(A, B, "11", 10, 0, 20), Ride(B, C, "61", 10, 30, 15));

		Assert.Equal(1, ViaRouting.RidesTo(journey, ToLocation(B)));
		Assert.Equal(2, ViaRouting.RidesTo(journey, ToLocation(C)));
		Assert.Null(ViaRouting.RidesTo(Trip(Ride(A, C, "5", 10, 0, 30)), ToLocation(B)));
	}

	private static JourneyQuery Query(Location? via = null) =>
		new()
		{
			From = ToLocation(A),
			To = ToLocation(C),
			Stopovers = via is null ? [] : [new(via)],
			DateTime = Day.AddHours(10),
			MaxResults = 3
		};

	private static Location ToLocation(Station station) =>
		new() { Id = station.Id, Name = station.Name, Kind = PlaceKind.Stop };

	private static Station Stop(string id, string name) => new() { Id = id, Name = name };

	/// <summary>A ride of the line that leaves at hour:minute and takes <paramref name="minutes"/>.</summary>
	private static JourneyLeg Ride(Station from, Station to, string line, int hour, int minute, int minutes)
	{
		DateTimeOffset start = Day.AddHours(hour).AddMinutes(minute);

		return new JourneyLeg
		{
			Mode = TransitMode.Tram,
			From = from,
			To = to,
			Line = new TransitLine { Name = line, Mode = TransitMode.Tram },
			ScheduledDeparture = start,
			ScheduledArrival = start.AddMinutes(minutes)
		};
	}

	private static Journey Trip(params JourneyLeg[] legs) =>
		new() { Legs = legs, From = legs[0].From, To = legs[^1].To, Id = "route", Context = "session" };
}

/// <summary>Result count and earlier/later pages, against a synthetic timetable.</summary>
public sealed class JourneyWindowTests
{
	private static readonly DateTimeOffset Day = new(2026, 10, 5, 0, 0, 0, TimeSpan.FromHours(2));

	// ----- Number of journeys per search -----

	[Fact]
	public async Task A_short_answer_is_topped_up_to_the_requested_number()
	{
		var timetable = new Timetable();

		IReadOnlyList<Journey> journeys = await Fill(timetable, At(8, 0), JourneySearchMode.Departure, 7);

		Assert.Equal(Minutes(8, 0, 7), Starts(journeys));
	}

	[Fact]
	public async Task A_long_answer_is_cut_to_the_requested_number()
	{
		var timetable = new Timetable(answerSize: 6);

		IReadOnlyList<Journey> journeys = await Fill(timetable, At(8, 0), JourneySearchMode.Departure, 3);

		Assert.Equal(Minutes(8, 0, 3), Starts(journeys));
		Assert.Equal(1, timetable.Calls);
	}

	[Fact]
	public async Task Arrive_by_keeps_the_latest_arrivals_before_the_time()
	{
		var timetable = new Timetable();

		IReadOnlyList<Journey> journeys = await Fill(timetable, At(9, 0), JourneySearchMode.Arrival, 6);

		// Every 10 minutes, 20 minutes long: the last arrival up to 09:00 is the 08:40 departure.
		Assert.Equal(Minutes(7, 50, 6), Starts(journeys));
	}

	[Fact]
	public async Task The_service_enforces_the_number_for_every_provider()
	{
		var timetable = new Timetable();
		var service = new JourneyService([timetable]);

		JourneyResult result = await service.SearchAsync(Query(At(8, 0), JourneySearchMode.Departure, 9), TestContext.Current.CancellationToken);

		Assert.Equal(9, result.Journeys.Count);
	}

	// ----- Earlier / later -----

	[Fact]
	public async Task Later_continues_right_after_the_last_journey_without_repeats()
	{
		var timetable = new Timetable();
		IReadOnlyList<Journey> shown = await Fill(timetable, At(8, 0), JourneySearchMode.Departure, 5);

		PageResult page = await Page(timetable, shown, previous: false, 5);

		Assert.Equal(Minutes(8, 50, 5), Starts(page.Journeys));
	}

	[Fact]
	public async Task Earlier_ends_right_before_the_first_journey_without_repeats()
	{
		var timetable = new Timetable();
		IReadOnlyList<Journey> shown = await Fill(timetable, At(8, 0), JourneySearchMode.Departure, 5);

		PageResult page = await Page(timetable, shown, previous: true, 5);

		Assert.Equal(Minutes(7, 10, 5), Starts(page.Journeys));
	}

	[Fact]
	public async Task Pages_can_be_followed_repeatedly_in_both_directions()
	{
		var timetable = new Timetable();
		IReadOnlyList<Journey> shown = await Fill(timetable, At(12, 0), JourneySearchMode.Departure, 4);

		for (int i = 0; i < 3; i++)
		{
			shown = (await Page(timetable, shown, previous: false, 4)).Journeys;
		}

		Assert.Equal(Minutes(14, 0, 4), Starts(shown));

		for (int i = 0; i < 3; i++)
		{
			shown = (await Page(timetable, shown, previous: true, 4)).Journeys;
		}

		Assert.Equal(Minutes(12, 0, 4), Starts(shown));
	}

	[Fact]
	public async Task Later_in_an_arrive_by_list_follows_the_arrivals()
	{
		var timetable = new Timetable();
		IReadOnlyList<Journey> shown = await Fill(timetable, At(9, 0), JourneySearchMode.Arrival, 3);

		PageResult page = await Page(timetable, shown, previous: false, 3, JourneySearchMode.Arrival);

		Assert.Equal(Minutes(8, 50, 3), Starts(page.Journeys));
	}

	[Fact]
	public async Task The_end_of_service_gives_a_short_page_and_stops()
	{
		var timetable = new Timetable();
		IReadOnlyList<Journey> shown = await Fill(timetable, At(23, 0), JourneySearchMode.Departure, 3);

		PageResult page = await Page(timetable, shown, previous: false, 5);

		Assert.Equal(Minutes(23, 30, 3), Starts(page.Journeys));
		Assert.True(timetable.Calls <= 1 + 1 + JourneyWindow.MaxRounds);
	}

	[Fact]
	public async Task A_provider_that_repeats_itself_cannot_cause_a_loop()
	{
		var stubborn = new Timetable(ignoreTime: true);
		IReadOnlyList<Journey> shown = await Fill(stubborn, At(8, 0), JourneySearchMode.Departure, 4);
		int before = stubborn.Calls;

		PageResult page = await Page(stubborn, shown, previous: false, 4);

		Assert.Empty(page.Journeys);
		Assert.Null(page.Failure);
		Assert.True(stubborn.Calls - before <= JourneyWindow.MaxRounds);
	}

	[Fact]
	public async Task A_failing_provider_is_reported_when_nothing_was_found()
	{
		var timetable = new Timetable();
		IReadOnlyList<Journey> shown = await Fill(timetable, At(8, 0), JourneySearchMode.Departure, 3);

		timetable.Fail = true;

		PageResult page = await Page(timetable, shown, previous: false, 3);

		Assert.Empty(page.Journeys);
		Assert.Equal(JourneyOutcome.Failed, page.Failure?.Outcome);
	}

	[Fact]
	public async Task The_service_pages_without_a_provider_session()
	{
		var timetable = new Timetable();
		var service = new JourneyService([timetable]);
		JourneyQuery query = Query(At(8, 0), JourneySearchMode.Departure, 4);

		JourneyResult first = await service.SearchAsync(query, TestContext.Current.CancellationToken);
		JourneyResult later = await service.PageAsync(query, first.Journeys, previous: false, 4, TestContext.Current.CancellationToken);

		Assert.Equal(Minutes(8, 40, 4), Starts(later.Journeys));
		Assert.All(later.Journeys, journey => Assert.Null(journey.Context));
	}

	[Fact]
	public async Task The_service_uses_native_continuation_for_a_provider_session()
	{
		var provider = new ContinuationTimetable();
		var service = new JourneyService([provider]);
		Journey shown = Timetable.BuildForTest(At(8, 0));
		JourneyQuery query = Query(At(8, 0), JourneySearchMode.Departure, 3);

		JourneyResult result = await service.PageAsync(query, [shown], previous: false, 3, TestContext.Current.CancellationToken);

		Assert.Equal(1, provider.ContinuationCalls);
		Assert.Equal(0, provider.SearchCalls);
		Assert.Equal(Minutes(8, 30, 3), Starts(result.Journeys));
	}

	[Fact]
	public void Incomplete_journey_identity_is_stable()
	{
		Journey journey = Timetable.BuildForTest(null);

		Assert.Equal(JourneyWindow.IdentityOf(journey), JourneyWindow.IdentityOf(journey));
	}

	// ----- Helpers -----

	private static Task<IReadOnlyList<Journey>> Fill(Timetable timetable, DateTimeOffset time,
		JourneySearchMode mode, int wanted) => Search(timetable, Query(time, mode, wanted), wanted);

	private static async Task<IReadOnlyList<Journey>> Search(Timetable timetable, JourneyQuery query, int wanted)
	{
		JourneyResult first = await timetable.SearchAsync(query);

		return await JourneyWindow.FillAsync(timetable.SearchAsync, query, first.Journeys, wanted);
	}

	private static Task<PageResult> Page(Timetable timetable, IReadOnlyList<Journey> shown, bool previous,
		int wanted, JourneySearchMode mode = JourneySearchMode.Departure) =>
		JourneyWindow.PageAsync(timetable.SearchAsync, Query(At(8, 0), mode, wanted), shown, previous,
			wanted);

	private static JourneyQuery Query(DateTimeOffset time, JourneySearchMode mode, int wanted) =>
		new()
		{
			From = new Location { Id = "a", Name = "A" },
			To = new Location { Id = "b", Name = "B" },
			DateTime = time,
			SearchMode = mode,
			MaxResults = wanted
		};

	private static DateTimeOffset At(int hour, int minute) => Day.AddHours(hour).AddMinutes(minute);

	/// <summary>Departure minutes of the day, every 10 minutes.</summary>
	private static int[] Minutes(int hour, int minute, int count) =>
		[.. Enumerable.Range(0, count).Select(i => hour * 60 + minute + i * 10)];

	private static int[] Starts(IEnumerable<Journey> journeys) =>
		[.. journeys.Select(journey => (int)(JourneyWindow.PlannedStart(journey)!.Value - Day).TotalMinutes)];

	/// <summary>
	/// Line 1 every 10 minutes from 05:00 to 23:50, 20 minutes long. A search answers four journeys
	/// (departing from the time on, or arriving up to it), like a typical provider.
	/// </summary>
	private sealed class Timetable(int answerSize = 4, bool ignoreTime = false) : IJourneyProvider
	{
		private static readonly TimeSpan Ride = TimeSpan.FromMinutes(20);

		public int Calls { get; private set; }

		public bool Fail { get; set; }

		public Task<JourneyResult> SearchAsync(JourneyQuery query, CancellationToken cancellationToken = default)
		{
			Calls++;

			if (Fail) return Task.FromResult(JourneyResult.Failure("down"));

			IEnumerable<DateTimeOffset> all =
				Enumerable.Range(0, 114).Select(i => Day.AddHours(5).AddMinutes(i * 10));

			DateTimeOffset time = ignoreTime ? Day.AddHours(8) : query.DateTime;

			DateTimeOffset[] starts =
				query.SearchMode == JourneySearchMode.Arrival && !ignoreTime
					? [.. all.Where(start => start + Ride <= time).TakeLast(answerSize)]
					: [.. all.Where(start => start >= time).Take(answerSize)];

			return Task.FromResult(JourneyResult.Success([.. starts.Select(start => Build(start))]));
		}

		public static Journey BuildForTest(DateTimeOffset? start) => Build(start);

		private static Journey Build(DateTimeOffset? start)
		{
			var from = new Station { Id = "a", Name = "A" };
			var to = new Station { Id = "b", Name = "B" };

			DateTimeOffset time = start ?? Day.AddHours(8);
			return new Journey
			{
				From = from,
				To = to,
				Legs =
				[
					new JourneyLeg
					{
						Mode = TransitMode.Tram,
						From = from,
						To = to,
						Line = new TransitLine { Name = "1", Mode = TransitMode.Tram },
						ScheduledDeparture = start,
						ScheduledArrival = start is { } ? time + Ride : null,
						RealtimeDeparture = start is null ? time : null,
						RealtimeArrival = start is null ? time + Ride : null
					}]
			};
		}
	}

	private sealed class ContinuationTimetable : IJourneyProvider, IJourneyContinuationProvider
	{
		public int SearchCalls { get; private set; }
		public int ContinuationCalls { get; private set; }

		public Task<JourneyResult> SearchAsync(JourneyQuery query, CancellationToken cancellationToken = default)
		{
			SearchCalls++;
			return Task.FromResult(JourneyResult.Failure("unexpected_search"));
		}

		public Task<JourneyResult> GetAdjacentAsync(JourneyQuery query, Journey currentJourney, bool previous, int count,
			CancellationToken cancellationToken = default)
		{
			if (previous) return Task.FromResult(JourneyResult.Success([]));

			ContinuationCalls++;
			return Task.FromResult(JourneyResult.Success([.. Enumerable.Range(1, count).Select(i => Timetable.BuildForTest(At(8, 30).AddMinutes((i - 1) * 10)))]));
		}
	}
}

public sealed class JourneyFeasibilityTests
{
	private static readonly TimeSpan Zone = TimeSpan.FromHours(2);
	private static readonly Station A = new() { Id = "1", Name = "Hauptbahnhof" };
	private static readonly Station B = new() { Id = "2", Name = "Postplatz" };
	private static readonly Station C = new() { Id = "3", Name = "Schweriner Straße" };

	private static DateTimeOffset At(int hour, int minute) => new(2026, 10, 3, hour, minute, 0, Zone);

	private static StopTime Stop(Station station, bool arrivalCancelled = false, bool departureCancelled = false, bool cancelled = false) =>
		new()
		{
			Station = station,
			IsArrivalCancelled = arrivalCancelled,
			IsDepartureCancelled = departureCancelled,
			IsCancelled = cancelled || arrivalCancelled || departureCancelled
		};

	private static JourneyLeg Ride(Station from, Station to, DateTimeOffset dep, DateTimeOffset arr,
		StopTime? first = null, StopTime? last = null, DateTimeOffset? liveDep = null,
		DateTimeOffset? liveArr = null, bool cancelled = false) =>
		new()
		{
			Mode = TransitMode.Tram,
			From = from,
			To = to,
			Line = new TransitLine { Name = "9", Mode = TransitMode.Tram },
			ScheduledDeparture = dep,
			ScheduledArrival = arr,
			RealtimeDeparture = liveDep,
			RealtimeArrival = liveArr,
			Stops = [first ?? Stop(from), last ?? Stop(to)],
			IsCancelled = cancelled
		};

	private static Journey Of(params JourneyLeg[] legs) => new() { From = legs[0].From, To = legs[^1].To, Legs = legs };

	[Fact]
	public void A_normal_journey_is_possible()
	{
		Journey journey = Of(Ride(A, B, At(17, 21), At(17, 27)), Ride(B, C, At(17, 32), At(17, 36)));

		Assert.Null(journey.Block);
		Assert.False(journey.IsImpossible);
	}

	/// <summary>Altcotta on 25 December 2026: 2:20 min of walk are three minutes on the page, one minute is there: two are missing, unless the vehicle waits.</summary>
	[Theory]
	[InlineData(false, -120)]
	[InlineData(true, 0)]
	public void A_walk_longer_than_the_change_is_too_short_by_the_difference(bool ensured, int seconds)
	{
		Journey journey =
			new()
			{
				From = A,
				To = C,
				Legs = [Ride(A, B, At(17, 21), At(17, 27)), Ride(B, C, At(17, 28), At(17, 36))],
				Transfers =
				[
					new JourneyTransfer
					{
						Location = B,
						Kind = TransferKind.Walk,
						Duration = TimeSpan.FromSeconds(140),
						PreviousLegIndex = 0,
						NextLegIndex = 1,
						IsEnsured = ensured
					}]
			};

		BoundaryItem change = Assert.Single(TimelineBuilder.Build(journey).OfType<BoundaryItem>());

		Assert.Equal((TimeSpan.FromSeconds(seconds), !ensured), (change.Wait, change.Endangered));
	}

	[Fact]
	public void An_unserved_destination_stop_makes_the_journey_impossible()
	{
		Journey journey = Of(Ride(A, B, At(17, 21), At(17, 27)),
			Ride(B, C, At(17, 32), At(17, 36), last: Stop(C, arrivalCancelled: true)));

		JourneyBlock block = Assert.IsType<JourneyBlock>(journey.Block);

		Assert.Equal(JourneyBlockKind.AlightingNotServed, block.Kind);
		Assert.Equal(1, block.LegIndex);
		Assert.Equal("Schweriner Straße", block.Stop?.Name);
		Assert.False(journey.IsCancelled);
	}

	[Fact]
	public void An_unserved_boarding_stop_makes_the_journey_impossible()
	{
		Journey journey = Of(Ride(A, B, At(17, 21), At(17, 27), first: Stop(A, departureCancelled: true)));

		Assert.Equal(JourneyBlockKind.BoardingNotServed, journey.Block?.Kind);
	}

	[Fact]
	public void A_trip_cut_short_at_the_alighting_stop_is_still_possible()
	{
		// The vehicle ends early exactly where one gets off: only its departure is cancelled there.
		Journey journey = Of(Ride(A, B, At(17, 21), At(17, 27), last: Stop(B, departureCancelled: true)));

		Assert.Null(journey.Block);
	}

	[Fact]
	public void A_provider_without_directional_flags_blocks_both_ways()
	{
		Journey journey = Of(Ride(A, B, At(17, 21), At(17, 27), last: Stop(B, cancelled: true)));

		Assert.Equal(JourneyBlockKind.AlightingNotServed, journey.Block?.Kind);
	}

	[Fact]
	public void A_cancelled_ride_is_reported_first()
	{
		Journey journey = Of(Ride(A, B, At(17, 21), At(17, 27), cancelled: true));

		Assert.Equal(JourneyBlockKind.RideCancelled, journey.Block?.Kind);
		Assert.True(journey.IsCancelled);
	}

	[Fact]
	public void A_connection_is_broken_when_the_next_vehicle_leaves_before_the_first_arrives()
	{
		Journey journey =
			Of(Ride(A, B, At(17, 21), At(17, 27), liveArr: At(17, 34)), Ride(B, C, At(17, 32), At(17, 36)));

		JourneyBlock block = Assert.IsType<JourneyBlock>(journey.Block);

		Assert.Equal(JourneyBlockKind.ConnectionBroken, block.Kind);
		Assert.Equal(1, block.LegIndex);
	}

	[Fact]
	public void A_tight_but_reachable_connection_is_not_broken()
	{
		Journey journey =
			Of(Ride(A, B, At(17, 21), At(17, 27), liveArr: At(17, 31)), Ride(B, C, At(17, 32), At(17, 36)));

		Assert.Null(journey.Block);
	}

	[Fact]
	public void An_ensured_connection_is_never_broken_by_the_clock()
	{
		JourneyLeg[] legs =
		[
			Ride(A, B, At(17, 21), At(17, 27), liveArr: At(17, 34)),
			Ride(B, C, At(17, 32), At(17, 36))];

		Journey journey =
			new()
			{
				From = A,
				To = C,
				Legs = legs,
				Transfers =
				[
					new JourneyTransfer
					{
						Location = B,
						PreviousLegIndex = 0,
						NextLegIndex = 1,
						IsEnsured = true,
						IsGuaranteed = true
					}]
			};

		Assert.Null(journey.Block);
		Assert.True(JourneyFeasibility.IsEnsuredChange(journey, 0, 1));
	}

	[Fact]
	public void An_ensured_connection_does_not_excuse_a_skipped_stop()
	{
		JourneyLeg[] legs =
		[
			Ride(A, B, At(17, 21), At(17, 27), last: Stop(B, arrivalCancelled: true)),
			Ride(B, C, At(17, 32), At(17, 36))];

		Journey journey =
			new()
			{
				From = A,
				To = C,
				Legs = legs,
				Transfers = [new JourneyTransfer { Location = B, PreviousLegIndex = 0, NextLegIndex = 1, IsEnsured = true }]
			};

		Assert.Equal(JourneyBlockKind.AlightingNotServed, journey.Block?.Kind);
	}
}

/// <summary>A journey brought up to date from the runs of its own rides.</summary>
public sealed class JourneyRefresherTests
{
	private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;

	private static Station Stop(string id) => new() { Id = id, Name = id };

	private static StopTime Call(string id, int minutes) =>
		new() { Station = Stop(id), ScheduledArrival = Now.AddMinutes(minutes), ScheduledDeparture = Now.AddMinutes(minutes) };

	private static RunStop Run(string id, int minutes, int late = 0, DepartureState state = DepartureState.InTime) =>
		new() { Station = Stop(id), Scheduled = Now.AddMinutes(minutes), Realtime = Now.AddMinutes(minutes + late), State = state };

	/// <summary>A ride a, b, c with ten minutes between the stops.</summary>
	private static JourneyLeg Ride(int start, string? course = "voe:11011: :R:j27") =>
		new()
		{
			Mode = TransitMode.Tram,
			From = Stop("a"),
			To = Stop("c"),
			Line = new TransitLine { Name = "11", Mode = TransitMode.Tram },
			Vehicle = new Vehicle { StatelessId = course },
			ScheduledDeparture = Now.AddMinutes(start),
			ScheduledArrival = Now.AddMinutes(start + 20),
			Stops = [Call("a", start), Call("b", start + 10), Call("c", start + 20)]
		};

	private static Journey Trip(params JourneyLeg[] legs) => new() { Legs = legs, From = legs[0].From, To = legs[^1].To };

	private static Task<Journey?> Refresh(Journey journey, FakeRuns runs) =>
		new JourneyRefresher(new DepartureService([runs])).RefreshAsync(journey, 15, TestContext.Current.CancellationToken);

	[Fact]
	public async Task A_ride_to_come_is_asked_where_it_starts_and_takes_the_delay_of_its_run()
	{
		var runs = new FakeRuns([Run("z", -5), Run("a", 5, 1), Run("b", 15, 2), Run("c", 25, 3)]);

		Journey? fresh = await Refresh(Trip(Ride(5)), runs);

		Assert.Equal(("a", false), (runs.Asked[0].StopId, runs.Asked[0].IsArrival));
		Assert.Equal(TimeSpan.FromMinutes(1), fresh!.Legs[0].DepartureDelay);
		Assert.Equal(TimeSpan.FromMinutes(3), fresh.Legs[0].ArrivalDelay);
		Assert.Equal(TimeSpan.FromMinutes(2), fresh.Legs[0].Stops[1].DepartureDelay);
	}

	[Fact]
	public async Task A_ride_under_way_is_asked_where_it_ends()
	{
		// The vehicle waited where the ride started: the run names its arrival there, which is another time.
		var runs = new FakeRuns([Run("a", -11), Run("b", 5, 2), Run("c", 15, 2)]);

		Journey? fresh = await Refresh(Trip(Ride(-5)), runs);

		Assert.Equal(("c", true), (runs.Asked[0].StopId, runs.Asked[0].IsArrival));
		Assert.Null(fresh!.Legs[0].DepartureDelay);
		Assert.Equal(TimeSpan.FromMinutes(2), fresh.Legs[0].ArrivalDelay);
	}

	[Fact]
	public async Task The_same_times_again_are_the_same_journey()
	{
		var runs = new FakeRuns([Run("a", 5, 1), Run("b", 15, 1), Run("c", 25, 1)]);

		Journey? first = await Refresh(Trip(Ride(5)), runs);

		Assert.Same(first, await Refresh(first!, runs));
	}

	[Fact]
	public async Task A_ride_long_over_is_not_asked()
	{
		var runs = new FakeRuns([]);
		Journey journey = Trip(Ride(-60));

		Assert.Same(journey, await Refresh(journey, runs));
		Assert.Empty(runs.Asked);
	}

	[Fact]
	public async Task A_ride_that_cannot_be_asked_or_found_leaves_the_search_to_the_caller()
	{
		Assert.Null(await Refresh(Trip(Ride(5, course: null)), new FakeRuns([])));
		Assert.Null(await Refresh(Trip(Ride(5)), new FakeRuns([])));
		Assert.Null(await Refresh(Trip(Ride(5)), new FakeRuns([Run("a", 5), Run("b", 15), Run("x", 25)])));
	}

	[Fact]
	public void A_run_cancelled_at_every_stop_cancels_the_ride_and_a_restored_one_brings_it_back()
	{
		JourneyLeg cancelled = JourneyRefresher.Apply(Ride(5),
			[.. new[] { ("a", 5), ("b", 15), ("c", 25) }.Select(stop => Run(stop.Item1, stop.Item2, 0, DepartureState.Cancelled))])!;

		Assert.True(cancelled.IsCancelled);
		Assert.True(cancelled.Stops[0].CannotBoard);
		Assert.False(JourneyRefresher.Apply(cancelled, [Run("a", 5), Run("b", 15), Run("c", 25)])!.IsCancelled);
	}

	private sealed class FakeRuns(IReadOnlyList<RunStop> run) : IDepartureProvider
	{
		public List<Departure> Asked { get; } = [];

		public Task<DepartureBoard> GetDeparturesAsync(DepartureQuery query, CancellationToken cancellationToken = default) =>
			Task.FromResult(DepartureBoard.Empty);

		public Task<IReadOnlyList<RunStop>> GetRunAsync(Departure departure, int timeoutSeconds = 15,
			CancellationToken cancellationToken = default)
		{
			Asked.Add(departure);

			return Task.FromResult(run);
		}
	}
}

/// <summary>Reading the footpath of an EFA answer (shape as answered by efa.vvo-online.de on 2026-12-24).</summary>
public sealed class WalkDirectionsTests
{
	private const string Json =
		"""
		{"journeys":[
		 {"legs":[{"transportation":{"product":{"class":4}}},{"transportation":{"product":{"class":100}},"pathDescriptions":[{"turnDirection":"LEFT","name":"wrong","distance":5}]}]},
		 {"legs":[{"duration":120,"transportation":{"product":{"class":100}},"pathDescriptions":[
		  {"turnDirection":"UNKNOWN","manoeuvre":"ORIGIN","name":"","distance":0},
		  {"turnDirection":"STRAIGHT","manoeuvre":"KEEP","name":"","distance":44},
		  {"turnDirection":"RIGHT","manoeuvre":"TURN","name":"Dölzschener Straße/K 6276","distance":51},
		  {"turnDirection":"STRAIGHT","manoeuvre":"KEEP","name":"Dölzschener Straße","distance":20},
		  {"turnDirection":"STRAIGHT","manoeuvre":"CONTINUE","name":"","distance":9},
		  {"turnDirection":"SHARP_LEFT","manoeuvre":"TURN","name":"","distance":12}]}]}]}
		""";

	[Fact]
	public void The_footpath_only_journey_is_read_and_straight_stretches_are_one_step()
	{
		WalkPath walk = WalkDirections.Parse(Json);

		// The last 12 metres are too short for a step of their own.
		Assert.Equal([new WalkStep(WalkTurn.Straight, "", 44), new WalkStep(WalkTurn.Right, "Dölzschener Straße", 92)], walk.Steps);
		Assert.Equal((136, TimeSpan.FromSeconds(120)), (walk.Meters, walk.Duration));
	}

	/// <summary>Left and right again within a few metres is straight on; the longer part gives the name.</summary>
	[Fact]
	public void A_short_piece_belongs_to_the_step_after_it() =>
		Assert.Equal(
			[new WalkStep(WalkTurn.Straight, "A", 40), new WalkStep(WalkTurn.Straight, "B", 53), new WalkStep(WalkTurn.SharpRight, "C", 34)],
			Walk(("STRAIGHT", "A", 40), ("LEFT", "", 3), ("RIGHT", "B", 50), ("RIGHT", "", 4), ("SLIGHT_RIGHT", "C", 30)).Steps);

	/// <summary>Hauptbahnhof, tram platform 3 to track 13: stairs stay steps of their own however short, tracks are told from streets.</summary>
	[Fact]
	public void Stairs_and_tracks_are_kept_apart()
	{
		WalkPath walk = WalkDirections.Parse(
			"""
			{"journeys":[{"legs":[{"duration":420,"transportation":{"product":{"class":100}},"pathDescriptions":[
			 {"turnDirection":"UNKNOWN","name":"Hauptbahnhof/3","distance":0},
			 {"turnDirection":"LEFT","name":"12","distance":208,"properties":{"INDOOR_TYPE":"PLATFORM_WAY"}},
			 {"turnDirection":"SLIGHT_RIGHT","name":"Treppe abwärts zur Ebene 0","distance":11,"properties":{"INDOOR_TYPE":"STAIRS"}},
			 {"turnDirection":"SHARP_LEFT","name":"","distance":0},
			 {"turnDirection":"SLIGHT_RIGHT","name":"","distance":31,"properties":{"INDOOR_TYPE":"BUILDING_WAY"}},
			 {"turnDirection":"STRAIGHT","name":"Treppe aufwärts zur Ebene 1","distance":17,"properties":{"INDOOR_TYPE":"STAIRS"}},
			 {"turnDirection":"STRAIGHT","name":"13","distance":54,"properties":{"INDOOR_TYPE":"PLATFORM_WAY"}}]}]}]}
			""");

		Assert.Equal(
			[
				new WalkStep(WalkTurn.Left, "12", 208, WalkWay.Track),
				new WalkStep(WalkTurn.SlightRight, "", 11, WalkWay.Stairs, -1),
				new WalkStep(WalkTurn.Left, "", 31, WalkWay.Passage),
				new WalkStep(WalkTurn.Straight, "", 17, WalkWay.Stairs, 1),
				new WalkStep(WalkTurn.Straight, "13", 54, WalkWay.Track)],
			walk.Steps);
	}

	/// <summary>
	/// Kirschenstraße to Altgorbitzer Ring 30 as answered with its path (2026-12-29): twelve parts, six steps. Espenstraße
	/// goes straight on, though the words add up to a left turn, and eight metres there and back at its end lead nowhere.
	/// </summary>
	[Fact]
	public void A_winding_way_becomes_steps_one_can_follow()
	{
		WalkPath walk = WalkDirections.Parse(
			"""
			{"journeys":[{"legs":[{"duration":411,"transportation":{"product":{"class":100}},"coords":[
			 [51.046166,13.663645],[51.045951,13.663726],[51.045663,13.663825],[51.045663,13.663807],[51.045652,13.663744],[51.045646,13.663717],[51.045641,13.663681],[51.04529,13.663816],[51.045279,13.663771],[51.045161,13.663852],[51.045144,13.663807],[51.045082,13.663861],[51.044997,13.663932],[51.044901,13.664031],[51.044658,13.664319],[51.044505,13.664552],[51.044325,13.664858],[51.044161,13.665181],[51.044088,13.665298],[51.044008,13.665379],[51.043901,13.665424],[51.043856,13.665442],[51.043788,13.66546],[51.043771,13.665352],[51.043732,13.665379],[51.043743,13.665487],[51.043461,13.665325],[51.043444,13.665298],[51.043331,13.665325],[51.043201,13.665361],[51.043077,13.665397],[51.042947,13.665424],[51.042817,13.66546],[51.042822,13.665495],[51.042822,13.665513],[51.042828,13.665576]],"pathDescriptions":[
			 {"turnDirection":"STRAIGHT","name":"Kirschenstraße","distance":57,"fromCoordsIndex":0,"toCoordsIndex":2,"properties":{"INDOOR_TYPE":"PLATFORM_WAY"}},
			 {"turnDirection":"RIGHT","name":"","distance":10,"fromCoordsIndex":2,"toCoordsIndex":6},
			 {"turnDirection":"LEFT","name":"","distance":43,"fromCoordsIndex":6,"toCoordsIndex":8},
			 {"turnDirection":"LEFT","name":"","distance":14,"fromCoordsIndex":8,"toCoordsIndex":9},
			 {"turnDirection":"RIGHT","name":"","distance":3,"fromCoordsIndex":9,"toCoordsIndex":10},
			 {"turnDirection":"LEFT","name":"Espenstraße","distance":193,"fromCoordsIndex":10,"toCoordsIndex":22},
			 {"turnDirection":"RIGHT","name":"Altgorbitzer Ring","distance":7,"fromCoordsIndex":22,"toCoordsIndex":23},
			 {"turnDirection":"LEFT","name":"","distance":4,"fromCoordsIndex":23,"toCoordsIndex":24},
			 {"turnDirection":"LEFT","name":"","distance":7,"fromCoordsIndex":24,"toCoordsIndex":25},
			 {"turnDirection":"SHARP_RIGHT","name":"","distance":35,"fromCoordsIndex":25,"toCoordsIndex":27},
			 {"turnDirection":"SLIGHT_LEFT","name":"Wirtschaftsweg","distance":70,"fromCoordsIndex":27,"toCoordsIndex":32},
			 {"turnDirection":"LEFT","name":"Außenrampe","distance":8,"fromCoordsIndex":32,"toCoordsIndex":35}]}]}]}
			""");

		Assert.Equal(
			[
				new WalkStep(WalkTurn.Straight, "Kirschenstraße", 57, WalkWay.Platform), new WalkStep(WalkTurn.Right, "", 10),
				new WalkStep(WalkTurn.Left, "", 43), new WalkStep(WalkTurn.Straight, "Espenstraße", 210),
				new WalkStep(WalkTurn.SlightRight, "", 53), new WalkStep(WalkTurn.SlightLeft, "", 78, WalkWay.Access)],
			walk.Steps);
		Assert.Equal(WalkStart.Left, walk.Goal);
	}

	/// <summary>
	/// Kirschenstraße, tram 7 to Espenstraße as answered: the first part is the platform, named after the stop, and runs
	/// against the direction the tram came in. A crossing with lights has two kinds at once.
	/// </summary>
	[Fact]
	public void The_first_step_is_told_from_the_vehicle_and_a_platform_is_no_street()
	{
		WalkPath walk = WalkDirections.Parse(
			"""
			{"journeys":[{"legs":[{"duration":200,"transportation":{"product":{"class":100}},"pathDescriptions":[
			 {"turnDirection":"UNKNOWN","name":"","distance":0,"skyDirection":0},
			 {"turnDirection":"STRAIGHT","name":"Kirschenstraße","distance":57,"skyDirection":171,"properties":{"INDOOR_TYPE":"PLATFORM_WAY"}},
			 {"turnDirection":"LEFT","name":"","distance":20,"skyDirection":80,"properties":{"OUTDOOR_TYPE":["HIKING_TRAIL","TRAFFICLIGHT"]}},
			 {"turnDirection":"RIGHT","name":"Kirschenstraße","distance":40,"skyDirection":170}]}]}]}
			""");

		Assert.Equal(
			[
				new WalkStep(WalkTurn.Straight, "Kirschenstraße", 57, WalkWay.Platform), new WalkStep(WalkTurn.Left, "", 20, WalkWay.Crossing),
				new WalkStep(WalkTurn.Right, "Kirschenstraße", 40)],
			walk.Steps);

		double? travel = GeoMath.HeadingAtEnd([(51.045658, 13.663787), (51.046164, 13.663606)]);

		Assert.InRange(travel!.Value, 344, 350);
		Assert.Equal(WalkStart.Back, walk.StartFrom(travel));
		Assert.Null(walk.StartFrom(null));
	}

	/// <summary>
	/// Kapellenweg to Altgorbitzer Ring 30 as answered with its path (2026-12-25): the 90 metres named nothing lead 18
	/// metres back along the platform and then left, which the server does not say. The door is up a ramp on the right.
	/// </summary>
	[Fact]
	public void A_corner_inside_a_piece_is_a_turn()
	{
		WalkPath walk = WalkDirections.Parse(
			"""
			{"journeys":[{"legs":[{"duration":341,"transportation":{"product":{"class":100}},"coords":[
			 [51.040066,13.666043],[51.040066,13.666115],[51.040077,13.666115],[51.040077,13.666286],[51.040077,13.666331],[51.040094,13.666367],[51.040123,13.666394],[51.040156,13.666412],[51.040642,13.666412],[51.040738,13.666412],[51.040738,13.666493],[51.040885,13.666493],[51.040947,13.666493],[51.040987,13.666493],[51.041128,13.666448],[51.041258,13.666394],[51.041337,13.666349],[51.04141,13.666295],[51.042043,13.665522],[51.042088,13.665478],[51.042201,13.665397],[51.042308,13.665352],[51.042421,13.665316],[51.04245,13.665549],[51.042563,13.665522],[51.042687,13.665487],[51.042817,13.66546],[51.042822,13.665495],[51.042822,13.665513],[51.042828,13.665576]],"pathDescriptions":[
			 {"turnDirection":"UNKNOWN","name":"Kapellenweg","distance":0,"fromCoordsIndex":0,"toCoordsIndex":0},
			 {"turnDirection":"STRAIGHT","name":"Kapellenweg","distance":5,"skyDirection":97,"fromCoordsIndex":0,"toCoordsIndex":1},
			 {"turnDirection":"LEFT","name":"","distance":1,"skyDirection":0,"fromCoordsIndex":1,"toCoordsIndex":2,"properties":{"OUTDOOR_TYPE":"HIKING_TRAIL"}},
			 {"turnDirection":"RIGHT","name":"","distance":90,"skyDirection":91,"fromCoordsIndex":2,"toCoordsIndex":9,"properties":{"OUTDOOR_TYPE":"HIKING_TRAIL"}},
			 {"turnDirection":"RIGHT","name":"","distance":5,"skyDirection":90,"fromCoordsIndex":9,"toCoordsIndex":10,"properties":{"OUTDOOR_TYPE":"HIKING_TRAIL"}},
			 {"turnDirection":"LEFT","name":"Altgorbitzer Ring","distance":210,"skyDirection":359,"fromCoordsIndex":10,"toCoordsIndex":22},
			 {"turnDirection":"RIGHT","name":"Wirtschaftsweg","distance":16,"skyDirection":80,"fromCoordsIndex":22,"toCoordsIndex":23},
			 {"turnDirection":"LEFT","name":"Wirtschaftsweg","distance":41,"skyDirection":350,"fromCoordsIndex":23,"toCoordsIndex":26},
			 {"turnDirection":"RIGHT","name":"Außenrampe","distance":8,"skyDirection":80,"fromCoordsIndex":26,"toCoordsIndex":29,"properties":{"OUTDOOR_TYPE":"OUTDOOR_RAMP"}}]}]}]}
			""");

		Assert.Equal(
			[(WalkTurn.Left, ""), (WalkTurn.Straight, "Altgorbitzer Ring"), (WalkTurn.Right, ""), (WalkTurn.Left, "")],
			walk.Steps.Skip(1).Select(step => (step.Turn, step.Name)));
		Assert.InRange(walk.Steps[0].Meters, 20, 30);
		Assert.Equal((376, 30, WalkStart.Right, WalkStart.Back), (walk.Meters, walk.Line.Count, walk.Goal, walk.StartFrom(271.8)));
	}

	/// <summary>
	/// Adlergasse 6 to Bahnhof Mitte as answered (2026-12-25): lights are steps of their own and name the street they lead
	/// across, the passage through the station is told from them, and the house stands north-west of its street.
	/// </summary>
	[Fact]
	public void Crossings_and_passages_are_steps_of_their_own()
	{
		WalkPath walk = WalkDirections.Parse(
			"""
			{"journeys":[{"legs":[{"duration":374,"transportation":{"product":{"class":100}},"coords":[[51.05609,13.72145],[51.05579,13.72097]],"pathDescriptions":[
			 {"turnDirection":"STRAIGHT","name":"Adlergasse","distance":47,"skyDirection":225,"fromCoordsIndex":0,"toCoordsIndex":1},
			 {"turnDirection":"LEFT","name":"Wachsbleichstraße","distance":43,"skyDirection":114},
			 {"turnDirection":"LEFT","name":"Weißeritzstraße","distance":85,"skyDirection":45},
			 {"turnDirection":"RIGHT","name":"Fußgängerampel","distance":23,"skyDirection":137,"properties":{"OUTDOOR_TYPE":"TRAFFICLIGHT"}},
			 {"turnDirection":"STRAIGHT","name":"","distance":1,"skyDirection":137,"properties":{"OUTDOOR_TYPE":"HIKING_TRAIL"}},
			 {"turnDirection":"LEFT","name":"","distance":7,"skyDirection":47,"properties":{"OUTDOOR_TYPE":"HIKING_TRAIL"}},
			 {"turnDirection":"RIGHT","name":"","distance":47,"skyDirection":131,"properties":{"OUTDOOR_TYPE":"HIKING_TRAIL"}},
			 {"turnDirection":"STRAIGHT","name":"","distance":46,"skyDirection":129,"properties":{"INDOOR_TYPE":"BUILDING_WAY"}},
			 {"turnDirection":"STRAIGHT","name":"","distance":5,"skyDirection":134,"properties":{"OUTDOOR_TYPE":"HIKING_TRAIL"}},
			 {"turnDirection":"RIGHT","name":"Könneritzstraße/B 173","distance":9,"skyDirection":220},
			 {"turnDirection":"LEFT","name":"Fußgängerampel","distance":3,"skyDirection":130,"properties":{"OUTDOOR_TYPE":"TRAFFICLIGHT"}},
			 {"turnDirection":"LEFT","name":"Bahnhof Mitte / Könneritzstraße","distance":8,"skyDirection":48,"properties":{"INDOOR_TYPE":"PLATFORM_WAY"}}]}]}]}
			""",
			from: (51.05614, 13.72138));

		Assert.Equal(
			[
				new WalkStep(WalkTurn.Straight, "Adlergasse", 47), new WalkStep(WalkTurn.Left, "Wachsbleichstraße", 43),
				new WalkStep(WalkTurn.Left, "Weißeritzstraße", 85), new WalkStep(WalkTurn.Right, "Weißeritzstraße", 23, WalkWay.Crossing),
				new WalkStep(WalkTurn.Straight, "", 55), new WalkStep(WalkTurn.Straight, "", 51, WalkWay.Passage),
				new WalkStep(WalkTurn.Straight, "Könneritzstraße", 20, WalkWay.Crossing)],
			walk.Steps);
		Assert.Equal((WalkStart.Right, WalkStart.Left), (walk.OutOfHouse, walk.Goal));
	}

	/// <summary>S-Bf. Freiberger Straße, platform 3 to 2 as answered: right across the tracks, then left; a footpath's slight bend is none.</summary>
	[Theory]
	[InlineData("Fußgängerampel", "Fußweg", "Fußweg")]
	[InlineData("traffic light", "shared-use path", "sidewalk")]
	public void A_short_crossing_keeps_its_turn(string light, string path, string sidewalk)
	{
		WalkPath walk = WalkDirections.Parse(
			$$$"""
			{"journeys":[{"legs":[{"duration":281,"transportation":{"product":{"class":100}},"pathDescriptions":[
			 {"turnDirection":"STRAIGHT","name":"S-Bahnhof Freiberger Straße","distance":38,"skyDirection":342,"properties":{"OUTDOOR_TYPE":"HIKING_TRAIL"}},
			 {"turnDirection":"RIGHT","name":"{{{light}}}","distance":8,"skyDirection":72,"properties":{"OUTDOOR_TYPE":"TRAFFICLIGHT"}},
			 {"turnDirection":"LEFT","name":"","distance":22,"skyDirection":3,"properties":{"OUTDOOR_TYPE":"HIKING_TRAIL"}},
			 {"turnDirection":"SLIGHT_LEFT","name":"{{{path}}}","distance":18,"skyDirection":344},
			 {"turnDirection":"RIGHT","name":"{{{light}}}","distance":26,"skyDirection":75,"properties":{"OUTDOOR_TYPE":"TRAFFICLIGHT"}},
			 {"turnDirection":"SLIGHT_LEFT","name":"{{{sidewalk}}}","distance":7,"skyDirection":359},
			 {"turnDirection":"SLIGHT_LEFT","name":"{{{light}}}","distance":17,"skyDirection":342,"properties":{"OUTDOOR_TYPE":"TRAFFICLIGHT"}},
			 {"turnDirection":"RIGHT","name":"S-Bahnhof Freiberger Straße","distance":19,"skyDirection":72,"properties":{"OUTDOOR_TYPE":"HIKING_TRAIL","INDOOR_TYPE":"PLATFORM_WAY"}}]}]}]}
			""");

		Assert.Equal(
			[
				(WalkTurn.Straight, 38, WalkWay.Street), (WalkTurn.Right, 8, WalkWay.Crossing), (WalkTurn.Left, 40, WalkWay.Street),
				(WalkTurn.Right, 26, WalkWay.Crossing), (WalkTurn.Left, 24, WalkWay.Crossing), (WalkTurn.Right, 19, WalkWay.Platform)],
			walk.Steps.Select(step => (step.Turn, step.Meters, step.Way)));
		Assert.All(walk.Steps.Where(step => step.Way == WalkWay.Crossing), step => Assert.Empty(step.Name));
	}

	[Theory]
	[InlineData(350, 10, WalkStart.Ahead)]
	[InlineData(90, 0, WalkStart.Right)]
	[InlineData(0, 90, WalkStart.Left)]
	[InlineData(10, 200, WalkStart.Back)]
	public void The_start_is_seen_in_the_direction_of_travel(int heading, double travel, WalkStart start) =>
		Assert.Equal(start, new WalkPath([], null, heading).StartFrom(travel));

	[Theory]
	[InlineData("Pennricher Straße", "Pennricher Straße", true)]
	[InlineData("S-Bahnhof Freiberger Straße", "Freiberger Straße", true)]
	[InlineData("S-Bahnhof Freiberger Straße", "S-Bf. Freiberger Straße", true)]
	[InlineData("Mittelstraße", "Bahnhof Mitte", false)]
	[InlineData("Am Bahnhof", "Bahnhof", false)]
	[InlineData("Pennricher Straße", "Dresden Pennricher Straße", true)]
	[InlineData("Rudolf-Renner-Straße", "Pennricher Straße", false)]
	[InlineData("", "Pennricher Straße", false)]
	[InlineData("Pennricher Straße", null, false)]
	public void A_way_named_like_the_stop_is_recognised(string way, string? stop, bool named) =>
		Assert.Equal(named, new WalkStep(WalkTurn.Straight, way, 85).IsNamedLike(stop));

	/// <summary>A point or a few metres are no direction.</summary>
	[Fact]
	public void A_way_too_short_has_no_heading()
	{
		Assert.Null(GeoMath.HeadingAtEnd([(51.0, 13.7)]));
		Assert.Null(GeoMath.HeadingAtEnd([(51.0, 13.7), (51.0001, 13.7)]));
	}

	/// <summary>
	/// Adlergasse 6 > Weißeritzstraße (live, 2026-12-26): along Friedrichstraße, then "left, Friedrichstraße, 15 m" to the
	/// platform on the far side. Turning onto the street one walks along is crossing it, not a second Friedrichstraße.
	/// </summary>
	[Fact]
	public void Turning_onto_the_same_street_for_a_few_metres_crosses_it()
	{
		const string Answer = """
			{"journeys":[{"legs":[{"duration":261,"transportation":{"product":{"class":100}},"coords":[[51.056099,13.721452],[51.056093,13.721443],[51.056342,13.721829],[51.056472,13.722026],[51.056652,13.722323],[51.056658,13.722305],[51.056715,13.72235],[51.056816,13.72244],[51.056861,13.722485],[51.057008,13.72261],[51.057183,13.722754],[51.05733,13.722862],[51.057353,13.722871],[51.057663,13.722997],[51.057782,13.723104],[51.058098,13.723365],[51.058166,13.723446],[51.058183,13.723455],[51.058183,13.723446],[51.058239,13.723284],[51.058245,13.723284],[51.058245,13.723293]],"pathDescriptions":[{"turnDirection":"UNKNOWN","name":"Adlergasse","distance":0,"fromCoordsIndex":0,"toCoordsIndex":1},{"turnDirection":"STRAIGHT","name":"Adlergasse","skyDirection":45,"distance":86,"fromCoordsIndex":1,"toCoordsIndex":4,"properties":{"TRACK_ILLUMINATED":"true"}},{"turnDirection":"LEFT","name":"Seminarstraße","skyDirection":296,"distance":1,"fromCoordsIndex":4,"toCoordsIndex":5,"properties":{"TRACK_ILLUMINATED":"true"}},{"turnDirection":"STRAIGHT","name":"Friedrichstraße","skyDirection":26,"distance":186,"fromCoordsIndex":5,"toCoordsIndex":16,"properties":{"OUTDOOR_TYPE":"HIKING_TRAIL","TRACK_ILLUMINATED":"true"}},{"turnDirection":"LEFT","name":"Friedrichstraße","skyDirection":307,"distance":15,"fromCoordsIndex":16,"toCoordsIndex":19,"properties":{"TRACK_ILLUMINATED":"true"}},{"turnDirection":"RIGHT","name":"Wirtschaftsweg","skyDirection":33,"distance":1,"fromCoordsIndex":19,"toCoordsIndex":21}]}]}]}
			""";

		WalkPath path = WalkDirections.Parse(Answer, (51.05614, 13.72138), (51.05825, 13.72328));

		Assert.Equal(
			[(WalkTurn.Straight, WalkWay.Street, "Adlergasse"), (WalkTurn.Straight, WalkWay.Street, "Friedrichstraße"), (WalkTurn.Left, WalkWay.Crossing, "Friedrichstraße")],
			path.Steps.Select(step => (step.Turn, step.Way, step.Name)));
		Assert.Equal(289, path.Steps.Sum(step => step.Meters));
		Assert.Equal(WalkStart.Right, path.Goal);
	}

	/// <summary>The server counts points it leaves out of the path: here the indexes lead one too far from the second part on.</summary>
	[Fact]
	public void Indexes_past_the_end_of_the_path_do_not_shift_the_turns()
	{
		WalkPath walk = WalkDirections.Parse(
			"""
			{"journeys":[{"legs":[{"transportation":{"product":{"class":100}},"coords":[[51.05,13.7],[51.0509,13.7],[51.0509,13.70143],[51.0518,13.70143]],"pathDescriptions":[
			 {"turnDirection":"STRAIGHT","name":"A","distance":100,"fromCoordsIndex":0,"toCoordsIndex":1},
			 {"turnDirection":"RIGHT","name":"B","distance":100,"fromCoordsIndex":1,"toCoordsIndex":3},
			 {"turnDirection":"LEFT","name":"C","distance":100,"fromCoordsIndex":3,"toCoordsIndex":4}]}]}]}
			""");

		Assert.Equal([new(WalkTurn.Straight, "A", 100), new(WalkTurn.Right, "B", 100), new WalkStep(WalkTurn.Left, "C", 100)], walk.Steps);
	}

	private static WalkPath Walk(params (string Turn, string Name, int Meters)[] parts)
	{
		string steps = string.Join(",", parts.Select(part =>
			$$"""{"turnDirection":"{{part.Turn}}","name":"{{part.Name}}","distance":{{part.Meters}} }"""));

		return WalkDirections.Parse(
			$$$"""{"journeys":[{"legs":[{"transportation":{"product":{"class":100}},"pathDescriptions":[{{{steps}}}]}]}]}""");
	}

	[Theory]
	[InlineData("not json")]
	[InlineData("{}")]
	[InlineData("{\"journeys\":[]}")]
	[InlineData("{\"journeys\":[{\"legs\":[{\"transportation\":{\"product\":{\"class\":4}}}]}]}")]
	public void An_answer_without_a_footpath_has_no_steps(string json) => Assert.Empty(WalkDirections.Parse(json).Steps);

	/// <summary>The pace as a share of the normal time, which is the server's default; stairs only when they are avoided.</summary>
	[Theory]
	[InlineData(125, false, "&changeSpeed=125")]
	[InlineData(64, true, "&changeSpeed=64&imparedOptionsActive=1&noSolidStairs=1")]
	[InlineData(100, false, "&language=de")]
	public void The_request_carries_the_pace_and_the_stairs(int speed, bool noStairs, string end) =>
		Assert.EndsWith(end, WalkDirections.Query(51.03, 13.698, 51.04, 13.7, "de", speed, noStairs), StringComparison.Ordinal);

	[Fact]
	public void The_request_carries_longitude_first_and_asks_for_the_walk() =>
		Assert.Contains(
			"name_origin=13.69800:51.03000:WGS84%5Bdd.ddddd%5D&type_destination=coord&name_destination=13.70000:51.04000:WGS84%5Bdd.ddddd%5D&calcNumberOfTrips=1&itOptionsActive=1&trITMOTvalue100=60",
			WalkDirections.Query(51.03, 13.698, 51.04, 13.7, "de"), StringComparison.Ordinal);
}
