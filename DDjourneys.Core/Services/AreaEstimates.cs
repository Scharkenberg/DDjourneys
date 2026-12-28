using DDjourneys.Core.Diagnostics;
using DDjourneys.Core.Mapping;
using DDjourneys.Core.Models;
using DDjourneys.Core.Tracking.Live;

namespace DDjourneys.Core.Services;

/// <summary>
/// The vehicles inside a map view by the clock. Runs of one line and direction drive the same way with the same gaps, so
/// one run of each is asked for once and the others are told by a departure board: at the last stop a line serves in the
/// view, the board lists every run that is still on its way through it. A few boards a minute keep a whole view moving.
/// </summary>
public sealed class AreaEstimates(DepartureService departures)
{
	/// <summary>How often the map asks.</summary>
	public static readonly TimeSpan Every = TimeSpan.FromSeconds(60);

	/// <summary>Stops asked which lines are around, stops asked for the runs, and ways fetched per pass.</summary>
	private const int MostSeeds = 3, MostExits = 8, MostWays = 24;

	private const int Timeout = 12;

	/// <summary>A vehicle goes on this long after it has passed the stop whose board told it: it has left the view by then.</summary>
	private static readonly TimeSpan GoesOn = TimeSpan.FromMinutes(3);

	// The gaps between stops change with the time of day.
	private readonly TtlCache<Way> _ways = new(TimeSpan.FromHours(2), 400);

	private readonly Dictionary<string, Way> _around = new(StringComparer.Ordinal);
	private readonly Dictionary<string, Known> _runs = new(StringComparer.Ordinal);
	private string _seeds = string.Empty;

	/// <summary>One line in one direction, by the timetable of the run it was read from.</summary>
	private sealed record Way(string Key, RunTrack Plan);

	private sealed record Known(EstimatedRun Run, string Way, DateTimeOffset Leaves);

	/// <summary>The runs around the last view, under way or about to come.</summary>
	public IReadOnlyList<EstimatedRun> Runs { get; private set; } = [];

	/// <summary>One pass over a view; <paramref name="stops"/> are the stops in and around it.</summary>
	public async Task UpdateAsync(MapViewport view, IReadOnlyList<Location> stops, CancellationToken cancellationToken)
	{
		Location[] seeds = Seeds(view, stops);

		if (seeds.Length == 0) return;

		string asked = string.Join('|', seeds.Select(stop => stop.Id));
		Dictionary<string, IReadOnlyList<Departure>> boards = new(StringComparer.Ordinal);

		// Which lines are around is asked once per view.
		if (asked != _seeds)
		{
			await AskAsync(seeds, boards, cancellationToken).ConfigureAwait(false);

			_around.Clear();
			await LearnAsync(boards, cancellationToken).ConfigureAwait(false);
			_seeds = asked;
		}

		// Where each line leaves the view; most of them share a few stops.
		var exits = _around.Values.Select(way => (Way: way, At: ExitOf(way.Plan, view))).Where(exit => exit.At > 0)
			.GroupBy(exit => exit.Way.Plan.Stops[exit.At].Id!, StringComparer.Ordinal).OrderByDescending(group => group.Count()).Take(MostExits).ToArray();

		await AskAsync([.. exits.Where(exit => !boards.ContainsKey(exit.Key)).Select(exit =>
			new Location { Id = exit.Key, ProviderId = seeds[0].ProviderId, Name = exit.First().Way.Plan.Stops[exit.First().At].Name ?? string.Empty, Kind = PlaceKind.Stop })],
			boards, cancellationToken).ConfigureAwait(false);

		foreach (var exit in exits)
		{
			Dictionary<string, int> at = exit.DistinctBy(item => item.Way.Key).ToDictionary(item => item.Way.Key, item => item.At, StringComparer.Ordinal);

			foreach (Departure row in boards[exit.Key])
			{
				string way = KeyOf(row);

				if (at.TryGetValue(way, out int stop)) Take(row, _around[way], stop);
			}
		}

		DateTimeOffset now = DateTimeOffset.UtcNow;
		HashSet<string> through = [.. exits.SelectMany(exit => exit.Select(item => item.Way.Key))];

		foreach (string over in _runs.Where(known => known.Value.Leaves + GoesOn < now || !through.Contains(known.Value.Way)).Select(known => known.Key).ToArray())
		{
			_runs.Remove(over);
		}

		Runs = [.. _runs.Values.Select(known => known.Run)];
		DiagnosticLog.Write($"[Estimate] view: {boards.Count} boards, {_around.Count} ways, {Runs.Count} runs");

		// Lines that the first stops did not know show up at the exits: they join with the next pass.
		await LearnAsync(boards, cancellationToken).ConfigureAwait(false);
	}

	/// <summary>One row of the board at the stop where the way leaves the view.</summary>
	private void Take(Departure row, Way way, int stop)
	{
		DateTimeOffset planned = way.Plan.Stops[stop].Time!.Value;

		// By the start of the run: the same vehicle whatever stop tells it.
		string key = $"{way.Key}|{(way.Plan.Start + (row.Scheduled - planned)).ToUnixTimeSeconds() / 60}";

		if (row.IsCancelled)
		{
			_runs.Remove(key);

			return;
		}

		EstimatedRun run = _runs.TryGetValue(key, out Known? known) ? known.Run
			: new EstimatedRun(key, row.Line.Name, way.Plan) { Direction = row.Line.Destination };

		// Two shifts in one: this run is later than the one the way was read from, and late.
		run.Follow(way.Plan, row.Effective - planned, row.Delay);
		run.Departure = row;
		_runs[key] = new Known(run, way.Key, row.Effective);
	}

	/// <summary>The stop in the middle of the view, then the ones farthest from those already taken.</summary>
	private static Location[] Seeds(MapViewport view, IReadOnlyList<Location> stops)
	{
		List<Location> inside = [.. stops.Where(stop => !string.IsNullOrWhiteSpace(stop.Id) && Contains(view, stop.Latitude, stop.Longitude))];
		List<Location> seeds = [];

		while (seeds.Count < MostSeeds && inside.Count > 0)
		{
			Location next = seeds.Count == 0
				? inside.MinBy(stop => Meters(stop, view.Latitude, view.Longitude))!
				: inside.MaxBy(stop => seeds.Min(seed => Meters(stop, seed.Latitude!.Value, seed.Longitude!.Value)))!;

			seeds.Add(next);
			inside.Remove(next);
		}

		return [.. seeds];

		static double Meters(Location stop, double latitude, double longitude) =>
			GeoMath.DistanceMeters(stop.Latitude!.Value, stop.Longitude!.Value, latitude, longitude);
	}

	private static bool Contains(MapViewport view, double? latitude, double? longitude) =>
		latitude is { } lat && longitude is { } lon && lat >= view.South && lat <= view.North && lon >= view.West && lon <= view.East;

	/// <summary>
	/// The last stop of the way inside the view, 0 when it does not come through. Where the line ends it is the stop before:
	/// what arrives there departs no more.
	/// </summary>
	private static int ExitOf(RunTrack way, MapViewport view)
	{
		for (int i = way.Stops.Count - 1; i > 0; i--)
		{
			if (!Contains(view, way.Stops[i].Latitude, way.Stops[i].Longitude)) continue;

			int exit = Math.Min(i, way.Stops.Count - 2);

			return string.IsNullOrEmpty(way.Stops[exit].Id) ? 0 : exit;
		}

		return 0;
	}

	private static string KeyOf(Departure row) => $"{row.Id}|{row.Line.Name}|{row.Line.Destination}";

	/// <summary>The boards of the stops, four at a time; one that fails is empty for this pass.</summary>
	private async Task AskAsync(Location[] stops, Dictionary<string, IReadOnlyList<Departure>> boards, CancellationToken cancellationToken)
	{
		foreach (Location[] some in stops.Chunk(4))
		{
			IReadOnlyList<Departure>[] answers = await Task.WhenAll(some.Select(stop => BoardAsync(stop, cancellationToken))).ConfigureAwait(false);

			for (int i = 0; i < some.Length; i++) boards[some[i].Id!] = answers[i];
		}
	}

	private async Task<IReadOnlyList<Departure>> BoardAsync(Location stop, CancellationToken cancellationToken)
	{
		try
		{
			return (await departures.GetDeparturesAsync(new DepartureQuery { Stop = stop, Limit = 40, TimeoutSeconds = Timeout }, cancellationToken).ConfigureAwait(false)).Departures;
		}
		catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
		{
			DiagnosticLog.Write($"[Estimate] the board of {stop.Name} failed: {ex.Message}");

			return [];
		}
	}

	/// <summary>Fetches the ways of the lines on the boards that are not known yet, four at a time.</summary>
	private async Task LearnAsync(Dictionary<string, IReadOnlyList<Departure>> boards, CancellationToken cancellationToken)
	{
		List<Departure> open = [];

		foreach (Departure row in boards.Values.SelectMany(board => board).Where(row => !row.IsCancelled && row.Line.Mode != TransitMode.OnDemand).DistinctBy(KeyOf))
		{
			if (_ways.TryGet(KeyOf(row), out Way known)) _around[known.Key] = known;
			else if (open.Count < MostWays) open.Add(row);
		}

		foreach (Departure[] some in open.Chunk(4))
		{
			foreach (Way way in (await Task.WhenAll(some.Select(row => WayAsync(row, cancellationToken))).ConfigureAwait(false)).OfType<Way>())
			{
				_ways.Set(way.Key, way);
				_around[way.Key] = way;
			}
		}
	}

	private async Task<Way?> WayAsync(Departure row, CancellationToken cancellationToken)
	{
		try
		{
			RunDetail detail = await departures.GetRunDetailAsync(row, Timeout, cancellationToken).ConfigureAwait(false);

			// By the timetable: a delay is each run's own.
			CoursePoint[] stops = [.. CoursePoint.Of(RunCourse.Isolate(detail.Stops, row.Scheduled)).Select(stop => stop with { Time = stop.Scheduled ?? stop.Time })];

			return RunTrack.Create(stops, detail.Path) is { } plan ? new Way(KeyOf(row), plan) : null;
		}
		catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
		{
			DiagnosticLog.Write($"[Estimate] the way of line {row.Line.Name} failed: {ex.Message}");

			return null;
		}
	}
}
