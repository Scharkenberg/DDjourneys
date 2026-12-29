using DDjourneys.Core.Diagnostics;
using DDjourneys.Core.Mapping;
using DDjourneys.Core.Models;
using DDjourneys.Core.Tracking.Live;

namespace DDjourneys.Core.Services;

/// <summary>
/// The vehicles inside a map view by the clock. Runs of one line and direction drive the same way with the same gaps, so
/// one run of each is asked for once and the others are told by a departure board: at the last stop a line serves in the
/// view (or shortly before, where more lines meet), the board lists every run that is still on its way through it. A few
/// boards a minute keep a whole view moving.
/// </summary>
public sealed class AreaEstimates(DepartureService departures)
{
	/// <summary>How often the map asks.</summary>
	public static readonly TimeSpan Every = TimeSpan.FromSeconds(60);

	/// <summary>Stops asked which lines are around, stops asked for the runs, and ways fetched per pass.</summary>
	private const int MostSeeds = 3, MostExits = 10, MostWays = 24;

	/// <summary>Rows of a board. Where many trams meet, these are all trams: buses are asked for on their own there.</summary>
	private const int Rows = 40;

	private const ModeFilter Buses = ModeFilter.CityBus | ModeFilter.IntercityBus;

	private const int Timeout = 12;

	/// <summary>A vehicle goes on this long after it has passed the stop whose board told it: it has left the view by then.</summary>
	private static readonly TimeSpan GoesOn = TimeSpan.FromMinutes(5);

	// The gaps between stops change with the time of day.
	private readonly TtlCache<Way> _ways = new(TimeSpan.FromHours(2), 400);

	private readonly Dictionary<string, Way> _around = new(StringComparer.Ordinal);
	private readonly Dictionary<string, Known> _runs = new(StringComparer.Ordinal);
	private string _seeds = string.Empty;

	/// <summary>One line in one direction, by the timetable of the run it was read from.</summary>
	private sealed record Way(string Key, RunTrack Plan, bool IsBus);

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

		// Which lines are around is asked once per view, and again while a stop has not answered.
		if (asked != _seeds)
		{
			await AskAsync(seeds, _ => ModeFilter.All, boards, cancellationToken).ConfigureAwait(false);

			if (boards.Count > 0)
			{
				_around.Clear();
				await LearnAsync(boards, cancellationToken).ConfigureAwait(false);
			}

			if (boards.Count == seeds.Length)
			{
				_seeds = asked;
			}
		}

		Dictionary<string, Dictionary<string, int>> exits = ExitsOf(view);

		await AskAsync([.. exits.Where(exit => !boards.ContainsKey(exit.Key)).Select(exit => new Location
			{
				Id = exit.Key,
				ProviderId = seeds[0].ProviderId,
				Name = _around[exit.Value.First().Key].Plan.Stops[exit.Value.First().Value].Name ?? string.Empty,
				Kind = PlaceKind.Stop
			})], stop => ModesAt(exits[stop.Id!].Keys), boards, cancellationToken).ConfigureAwait(false);

		foreach ((string id, Dictionary<string, int> ways) in exits)
		{
			foreach (Departure row in boards.GetValueOrDefault(id, []))
			{
				string way = KeyOf(row);

				if (ways.TryGetValue(way, out int stop)) Take(row, _around[way], stop);
			}
		}

		DateTimeOffset now = DateTimeOffset.UtcNow;
		HashSet<string> through = [.. exits.Values.SelectMany(ways => ways.Keys)];

		foreach (string over in _runs.Where(known => known.Value.Leaves + GoesOn < now || !through.Contains(known.Value.Way)).Select(known => known.Key).ToArray())
		{
			_runs.Remove(over);
		}

		Runs = [.. _runs.Values.Select(known => known.Run)];
		DiagnosticLog.Write($"[Estimate] view: {boards.Count} boards, {through.Count} of {_around.Count} ways, {Runs.Count} runs");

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

		run.Follow(way.Plan, stop, row);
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
	/// The few stops whose boards tell the most lines: by stop, the ways it stands for and its place on each. A way can be
	/// told by one of the last three stops it serves in the view, its very last one first.
	/// </summary>
	private Dictionary<string, Dictionary<string, int>> ExitsOf(MapViewport view)
	{
		Dictionary<string, Dictionary<string, int>> open = new(StringComparer.Ordinal), exits = new(StringComparer.Ordinal);

		foreach (Way way in _around.Values)
		{
			int last = way.Plan.Stops.Count - 1;

			while (last > 0 && !Contains(view, way.Plan.Stops[last].Latitude, way.Plan.Stops[last].Longitude)) last--;

			if (last == 0) continue;

			// Where the line ends it is the stop before: what arrives there departs no more.
			last = Math.Min(last, way.Plan.Stops.Count - 2);

			for (int i = last; i > Math.Max(0, last - 3); i--)
			{
				if (way.Plan.Stops[i] is not { Id: { Length: > 0 } id } stop || !Contains(view, stop.Latitude, stop.Longitude)) continue;
				if (!open.TryGetValue(id, out Dictionary<string, int>? ways)) open[id] = ways = new(StringComparer.Ordinal);

				ways.TryAdd(way.Key, i);
			}
		}

		while (exits.Count < MostExits && open.Count > 0 && open.MaxBy(stop => stop.Value.Count) is { Value.Count: > 0 } best)
		{
			open.Remove(best.Key);
			exits[best.Key] = best.Value;

			foreach (Dictionary<string, int> ways in open.Values)
			{
				foreach (string told in best.Value.Keys) ways.Remove(told);
			}
		}

		return exits;
	}

	private static string KeyOf(Departure row) => $"{row.Id}|{row.Line.Name}|{row.Line.Destination}";

	/// <summary>What a stop is asked for that stands for these ways: the buses alone, everything but the buses, or both.</summary>
	private ModeFilter ModesAt(IEnumerable<string> ways)
	{
		bool[] buses = [.. ways.Select(way => _around[way].IsBus).Distinct()];

		return buses.Length > 1 ? ModeFilter.All : buses[0] ? Buses : ModeFilter.All & ~Buses;
	}

	/// <summary>The boards of the stops, four at a time; one that fails is missing for this pass.</summary>
	private async Task AskAsync(Location[] stops, Func<Location, ModeFilter> modes, Dictionary<string, IReadOnlyList<Departure>> boards, CancellationToken cancellationToken)
	{
		foreach (Location[] some in stops.Chunk(4))
		{
			IReadOnlyList<Departure>?[] answers = await Task.WhenAll(some.Select(stop => BoardAsync(stop, modes(stop), cancellationToken))).ConfigureAwait(false);

			for (int i = 0; i < some.Length; i++)
			{
				if (answers[i] is { } rows) boards[some[i].Id!] = rows;
			}
		}
	}

	private async Task<IReadOnlyList<Departure>?> BoardAsync(Location stop, ModeFilter modes, CancellationToken cancellationToken)
	{
		try
		{
			IReadOnlyList<Departure> rows = (await departures.GetDeparturesAsync(
				new DepartureQuery { Stop = stop, Limit = Rows, Modes = modes, TimeoutSeconds = Timeout }, cancellationToken).ConfigureAwait(false)).Departures;

			// A board with room left holds everything.
			return modes != ModeFilter.All || rows.Count < Rows ? rows
				: [.. rows.Where(row => row.Line.Mode != TransitMode.Bus), .. await BoardAsync(stop, Buses, cancellationToken).ConfigureAwait(false) ?? []];
		}
		catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
		{
			DiagnosticLog.Write($"[Estimate] the board of {stop.Name} failed: {ex.Message}");

			return null;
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

			return RunTrack.Plan(CoursePoint.Of(RunCourse.Isolate(detail.Stops, row)), detail.Path) is { } plan ? new Way(KeyOf(row), plan, row.Line.Mode == TransitMode.Bus) : null;
		}
		catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
		{
			DiagnosticLog.Write($"[Estimate] the way of line {row.Line.Name} failed: {ex.Message}");

			return null;
		}
	}
}
