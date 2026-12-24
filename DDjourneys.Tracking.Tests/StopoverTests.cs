using DDjourneys.Core.Models;
using DDjourneys.Core.Providers.Abstractions;
using DDjourneys.Core.Services;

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
