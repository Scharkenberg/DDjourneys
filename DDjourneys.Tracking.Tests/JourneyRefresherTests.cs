using DDjourneys.Core.Models;
using DDjourneys.Core.Providers.Abstractions;
using DDjourneys.Core.Services;

namespace DDjourneys.Tracking.Tests;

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
