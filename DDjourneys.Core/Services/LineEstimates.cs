using DDjourneys.Core.Api;
using DDjourneys.Core.Diagnostics;
using DDjourneys.Core.Models;
using DDjourneys.Core.Providers;
using DDjourneys.Core.Providers.Vvo;
using DDjourneys.Core.Tracking.Live;

namespace DDjourneys.Core.Services;

/// <summary>
/// Every vehicle of chosen lines by the clock. The arrival boards of a line's ends (one small request each) list all
/// runs on their way there. One run of each pattern brings the way and the timetable for all of them; then a few runs a
/// pass are asked for their own times, in turns. The ends come from the runs themselves: where one starts and where it ends.
/// A run that passes one end on its way to another stands on both boards: the farther end tells it.
/// </summary>
public sealed class LineEstimates(DepartureService departures, NetworkService network, LineIndex index, ProviderRegistry providers)
{
	/// <summary>How often the page asks.</summary>
	public static readonly TimeSpan Every = TimeSpan.FromSeconds(60);

	/// <summary>Lines asked for at most: a filter is for the few lines one waits for.</summary>
	public const int MostLines = 5;

	/// <summary>Ends of one line, short runs included.</summary>
	private const int MostEnds = 6;

	/// <summary>Runs asked for their own times per pass; the others follow the delay their board says.</summary>
	private const int Again = 6;

	/// <summary>What arrives later than this is not under way yet, whatever the line.</summary>
	private static readonly TimeSpan Ahead = TimeSpan.FromHours(2);

	/// <summary>Runs from one origin that start closer together than this are one run on two boards.</summary>
	private static readonly TimeSpan SameStart = TimeSpan.FromMinutes(2);

	private const int Timeout = 12;

	private readonly List<Followed> _lines = [];

	/// <summary>One line and what is known about it.</summary>
	private sealed class Followed(string name)
	{
		public string Name { get; } = name;
		public Dictionary<string, Station> Ends { get; } = new(StringComparer.Ordinal);

		/// <summary>Ends that told no run of their own the last time.</summary>
		public HashSet<string> Quiet { get; } = new(StringComparer.Ordinal);

		/// <summary>The stop beside each end: it stands in where the end lists nothing of the line (the last stop is in the depot).</summary>
		public Dictionary<string, Station> Beside { get; } = new(StringComparer.Ordinal);

		public Dictionary<string, Pattern> Patterns { get; } = new(StringComparer.Ordinal);
		public List<Known> Runs { get; } = [];

		/// <summary>Rows whose run the service told no way of (it answers some with a single stop): another of the pattern is asked.</summary>
		public HashSet<(string Key, DateTimeOffset At)> Mute { get; } = [];
		public LineCourse? Course { get; set; }
		public int Pass { get; set; }

		/// <summary>No stop shows the line now: they are not asked again before this.</summary>
		public DateTimeOffset NotBefore { get; set; }
	}

	/// <summary>What all runs from the same origin to this end share: the way up to here (some may go on from here).</summary>
	private sealed record Pattern(IReadOnlyList<(double Latitude, double Longitude)> Path, RunTrack Plan)
	{
		public TimeSpan Lasts { get; } = Plan.End - Plan.Start;
	}

	/// <summary>Where and when a run starts by the timetable: that names it, whatever end lists it.</summary>
	private sealed record Origin(string? Stop, DateTimeOffset Leaves)
	{
		public bool Is(Origin other) => Stop == other.Stop && (Leaves - other.Leaves).Duration() <= SameStart;
	}

	/// <summary>One vehicle, told by the farthest end that lists it.</summary>
	private sealed class Known(EstimatedRun run, Origin origin, Pattern pattern)
	{
		public EstimatedRun Run { get; } = run;
		public Origin Origin { get; } = origin;
		public Pattern Pattern { get; set; } = pattern;

		/// <summary>When the run was asked for its own times, and whether it goes by them; until then by the timetable of its pattern.</summary>
		public DateTimeOffset Asked { get; set; }
		public bool ByOwnTimes { get; set; }
	}

	private sealed record Arrival(string End, string Key, Departure Row);

	/// <summary>The runs known now, under way or about to start.</summary>
	public IReadOnlyList<EstimatedRun> Runs { get; private set; } = [];

	/// <summary>The lines' courses, for the map under the vehicles.</summary>
	public IReadOnlyList<LineCourse> Courses { get; private set; } = [];

	/// <summary>
	/// One pass over the lines; each shows as soon as it is there. A line nobody knows a stop of has no vehicles, a failed
	/// request keeps what was known.
	/// </summary>
	public async Task UpdateAsync(IReadOnlyList<string> lines, CancellationToken cancellationToken)
	{
		_lines.RemoveAll(line => !lines.Contains(line.Name));

		foreach (string name in lines.Take(MostLines))
		{
			if (!_lines.Exists(line => line.Name == name)) _lines.Add(new Followed(name));
		}

		// Lines no longer asked for go at once.
		Publish();

		foreach (Followed line in _lines.ToArray())
		{
			try
			{
				await UpdateAsync(line, cancellationToken).ConfigureAwait(false);
			}
			catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
			{
				DiagnosticLog.Write($"[Estimate] line {line.Name} failed: {ex.GetType().Name} {ex.Message}");
			}

			if (cancellationToken.IsCancellationRequested) return;

			Publish();
		}
	}

	private void Publish()
	{
		Runs = [.. _lines.SelectMany(followed => followed.Runs).Select(known => known.Run)];
		Courses = [.. _lines.Select(followed => followed.Course).OfType<LineCourse>()];
	}

	private async Task UpdateAsync(Followed line, CancellationToken cancellationToken)
	{
		if (line.Ends.Count == 0 && !await FindEndsAsync(line, cancellationToken).ConfigureAwait(false)) return;

		DateTimeOffset now = DateTimeOffset.UtcNow;

		// An end that tells no run (one that starts at the depot begins at any stop) is asked again only now and then.
		HashSet<string> asked = [], quiet = [];
		List<Arrival> arrivals = [];

		if (line.Pass++ % 5 != 0) asked.UnionWith(line.Quiet);

		// A run from or to an end not known yet adds that end, which is asked in the same pass.
		while (line.Ends.Values.Where(end => !asked.Contains(end.Id)).ToArray() is { Length: > 0 } open)
		{
			asked.UnionWith(open.Select(end => end.Id));

			Arrival[]?[] boards = await Task.WhenAll(open.Select(end => ArrivalsAsync(end, line, cancellationToken))).ConfigureAwait(false);
			Arrival[] some = [.. boards.OfType<Arrival[]>().SelectMany(board => board)];

			arrivals.AddRange(some);

			for (int i = 0; i < open.Length; i++)
			{
				if (boards[i] is not { } board) continue;

				quiet.Add(open[i].Id);

				if (board.Any(arrival => arrival.Row.Effective < now + Ahead) || !line.Beside.TryGetValue(open[i].Id, out Station? beside)) continue;

				line.Quiet.Add(open[i].Id);
				AddEnd(line, beside, null);
			}

			await LearnAsync(line, some, now, cancellationToken).ConfigureAwait(false);
		}

		List<Origin> told = [];
		List<(Known Run, Departure Row)> again = [];

		// The farthest end first: a nearer one that lists the same run has nothing to add.
		foreach (Arrival arrival in arrivals.Where(arrival => arrival.Row.Effective < now + Ahead && line.Patterns.ContainsKey(arrival.Key))
			.OrderByDescending(arrival => line.Patterns[arrival.Key].Lasts))
		{
			Departure row = arrival.Row;
			Pattern pattern = line.Patterns[arrival.Key];
			RunTrack plan = pattern.Plan;
			Origin origin = new(plan.Stops[0].Id, plan.Start + (row.Scheduled - plan.Stops[^1].Time!.Value));

			if (told.Exists(origin.Is)) continue;

			told.Add(origin);
			quiet.Remove(arrival.End);
			line.Quiet.Remove(arrival.End);

			Known? known = line.Runs.Find(run => run.Origin.Is(origin));

			if (row.IsCancelled)
			{
				if (known is not null) line.Runs.Remove(known);

				continue;
			}

			// The farther end did not answer this time: what it told holds.
			if (known is not null && known.Pattern.Lasts > pattern.Lasts + SameStart) continue;

			if (known is null)
			{
				if (row.Effective - pattern.Lasts > now + Every) continue;

				known = new Known(new EstimatedRun($"{line.Name}|{origin.Stop}|{origin.Leaves.ToUnixTimeSeconds()}", row.Line.Name, plan), origin, pattern);
				line.Runs.Add(known);
			}
			else if (known.Pattern != pattern)
			{
				known.Pattern = pattern;
				known.ByOwnTimes = false;
			}

			// What the board says now against when the run was last known to arrive.
			if (known.ByOwnTimes) known.Run.Follow(row.Effective - known.Run.Arrives);
			else known.Run.Follow(plan, plan.Stops.Count - 1, row);

			known.Run.Departure = row;
			known.Run.Direction = plan.Stops[^1].Name;

			if (now - known.Asked > Every / 2) again.Add((known, row));
		}

		line.Quiet.UnionWith(quiet);

		// The latest first: a punctual one is where the timetable has it.
		foreach ((Known Run, Departure Row)[] some in again.OrderBy(item => item.Run.Asked).ThenByDescending(item => item.Row.Delay?.Duration())
			.Take(Again).Chunk(4))
		{
			await Task.WhenAll(some.Select(item => RefreshAsync(item.Run, item.Row, cancellationToken))).ConfigureAwait(false);
		}

		line.Runs.RemoveAll(known => known.Run.End + TimeSpan.FromMinutes(1) < now);

		DiagnosticLog.Write($"[Estimate] line {line.Name}: {line.Runs.Count} runs, {asked.Count} of {line.Ends.Count} ends asked, {line.Patterns.Count} patterns");
	}

	/// <summary>A board without what is of no use here: more of the line fits on it.</summary>
	private static ModeFilter ModesOf(TransitMode? mode) => mode switch
	{
		TransitMode.Tram => ModeFilter.Tram,
		TransitMode.SuburbanRail => ModeFilter.SuburbanRailway,
		TransitMode.RegionalTrain or TransitMode.LongDistanceTrain => ModeFilter.Train,
		TransitMode.Bus => ModeFilter.CityBus | ModeFilter.IntercityBus,
		_ => ModeFilter.All
	};

	/// <summary>What of the line arrives at one of its ends; null when the board did not come.</summary>
	private async Task<Arrival[]?> ArrivalsAsync(Station end, Followed line, CancellationToken cancellationToken)
	{
		DepartureBoard board;

		try
		{
			board = await departures.GetDeparturesAsync(
				new DepartureQuery { Stop = end.ToLocation(), IsArrival = true, Limit = 60, Modes = ModesOf(line.Course?.Mode), TimeoutSeconds = Timeout },
				cancellationToken).ConfigureAwait(false);
		}
		catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
		{
			DiagnosticLog.Write($"[Estimate] line {line.Name}, arrivals at {end.Name} failed: {ex.GetType().Name} {ex.Message}");

			return null;
		}

		// The same course from the same origin (an arrival names it) to the same end: the same stops with the same gaps.
		return [.. board.Departures.Where(row => LineCourseService.SameLine(row.Line.Name, line.Name))
			.Select(row => new Arrival(end.Id, $"{end.Id}|{(row.ProviderData is null ? row.Id : row.Line.Name)}|{row.Line.Destination}", row))];
	}

	/// <summary>
	/// Asks for the way of every new pattern that has a run under way or soon, a few at a time. The run asked for is one
	/// that has not set out yet, if the board reaches that far: nothing of it is forgotten.
	/// </summary>
	private async Task LearnAsync(Followed line, Arrival[] arrivals, DateTimeOffset now, CancellationToken cancellationToken)
	{
		Arrival[] samples = [.. arrivals.Where(arrival => !arrival.Row.IsCancelled && !line.Patterns.ContainsKey(arrival.Key)
				&& !line.Mute.Contains((arrival.Key, arrival.Row.Scheduled)))
			.GroupBy(arrival => arrival.Key)
			.Where(pattern => pattern.Any(arrival => arrival.Row.Effective < now + Ahead))
			.Select(pattern => pattern.MinBy(arrival => (arrival.Row.Scheduled - now - 0.75 * Ahead).Duration())!)];

		foreach (Arrival[] some in samples.Chunk(4))
		{
			await Task.WhenAll(some.Select(arrival => LearnAsync(line, arrival, cancellationToken))).ConfigureAwait(false);
		}
	}

	private async Task LearnAsync(Followed line, Arrival arrival, CancellationToken cancellationToken)
	{
		try
		{
			RunDetail detail = await departures.GetRunDetailAsync(arrival.Row, Timeout, cancellationToken).ConfigureAwait(false);
			IReadOnlyList<RunStop> run = RunCourse.Isolate(detail.Stops, arrival.Row);

			RunTrack? plan = RunTrack.Plan(CoursePoint.Of(UpTo(arrival.End, arrival.Row, run)), detail.Path);

			if (plan is null)
			{
				lock (line) line.Mute.Add((arrival.Key, arrival.Row.Scheduled));

				if (await FromOriginAsync(line, arrival, cancellationToken).ConfigureAwait(false) is not { } told) return;

				(run, plan, detail) = told;
			}

			lock (line)
			{
				line.Patterns[arrival.Key] = new Pattern(detail.Path, plan);
				AddEnd(line, run[0].Station, run[1].Station);
				AddEnd(line, run[^1].Station, run[^2].Station);
			}
		}
		catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
		{
			DiagnosticLog.Write($"[Estimate] a way of line {line.Name} failed: {ex.Message}");
		}
	}

	/// <summary>
	/// The way of a pattern whose arrivals tell none: a departure of the same course (the same row id) from its origin does.
	/// </summary>
	private async Task<(IReadOnlyList<RunStop> Run, RunTrack Plan, RunDetail Detail)?> FromOriginAsync(Followed line, Arrival arrival,
		CancellationToken cancellationToken)
	{
		if (arrival.Row.ProviderData is not null || arrival.Row.Line.Destination is not { Length: > 0 } name) return null;

		Station? origin;

		lock (line) origin = line.Ends.Values.FirstOrDefault(end => RunCourse.Holds(end.Name, name));

		if (origin is null) return null;

		DepartureBoard board = await departures.GetDeparturesAsync(
			new DepartureQuery { Stop = origin.ToLocation(), Limit = 60, Modes = ModesOf(line.Course?.Mode), TimeoutSeconds = Timeout },
			cancellationToken).ConfigureAwait(false);

		if (board.Departures.FirstOrDefault(row => !row.IsCancelled && row.Id == arrival.Row.Id
			&& LineCourseService.SameLine(row.Line.Name, line.Name)) is not { } next) return null;

		RunDetail detail = await departures.GetRunDetailAsync(next, Timeout, cancellationToken).ConfigureAwait(false);
		IReadOnlyList<RunStop> run = RunCourse.Isolate(detail.Stops, next);
		int last = run.Count - 1;

		while (last > 0 && run[last].Station.Id != arrival.End) last--;

		return last > 0 && RunTrack.Plan(CoursePoint.Of(run.Take(last + 1)), detail.Path) is { } plan ? (run, plan, detail) : null;
	}

	/// <summary>Asks a run for its own times; an answer with fewer stops than its pattern has is no better than the timetable.</summary>
	private async Task RefreshAsync(Known known, Departure row, CancellationToken cancellationToken)
	{
		try
		{
			IReadOnlyList<RunStop> stops = await departures.GetRunAsync(row, Timeout, cancellationToken).ConfigureAwait(false);
			RunTrack plan = known.Pattern.Plan;
			IReadOnlyList<CoursePoint> course =
				CoursePoint.Of(UpTo(plan.Stops[^1].Id, row, RunCourse.Isolate(stops, row)));

			known.Asked = DateTimeOffset.UtcNow;

			if (course.Count < plan.Stops.Count || RunTrack.Create(course, known.Pattern.Path, known.Asked) is not { } track) return;

			known.Run.Follow(track, TimeSpan.Zero);
			known.ByOwnTimes = true;
		}
		catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
		{
			DiagnosticLog.Write($"[Estimate] a run of line {row.Line.Name} failed: {ex.Message}");
		}
	}

	/// <summary>The run as far as the stop whose board lists it; empty when that stop is not on it at that time.</summary>
	private static IEnumerable<RunStop> UpTo(string? end, Departure row, IReadOnlyList<RunStop> run)
	{
		for (int i = run.Count - 1; i > 0; i--)
		{
			if (run[i].Station.Id == end && run[i].Scheduled is { } at && (at - row.Scheduled).Duration() < TimeSpan.FromSeconds(90)) return run.Take(i + 1);
		}

		return [];
	}

	private static void AddEnd(Followed line, Station end, Station? beside)
	{
		if (line.Ends.Count - line.Quiet.Count >= MostEnds || string.IsNullOrWhiteSpace(end.Id)) return;
		if (line.Ends.TryAdd(end.Id, end) && beside is not null) line.Beside[end.Id] = beside;
	}

	/// <summary>The two ends of the line, from a stop where it leaves now: where the app saw it last, else one of the city's hubs that names it.</summary>
	private async Task<bool> FindEndsAsync(Followed line, CancellationToken cancellationToken)
	{
		if (DateTimeOffset.UtcNow < line.NotBefore) return false;

		string provider = providers.SelectedId;
		IndexedLine? seen = index.Search(provider, line.Name).FirstOrDefault(known => LineCourseService.SameLine(known.Name, line.Name));

		if (seen is not null && await FindEndsAsync(line, seen.SeenAt.ToLocation(), seen.Mode, cancellationToken).ConfigureAwait(false)) return true;

		if (provider == VvoProviderInfo.Id)
		{
			foreach ((string id, string name) in VvoProviderInfo.Hubs)
			{
				if (id == seen?.SeenAt.Id) continue;

				Location hub = new() { Id = id, ProviderId = provider, Name = name, Place = "Dresden", Kind = PlaceKind.Stop };
				IReadOnlyList<StopLine> lines = await network.GetStopLinesAsync(hub, cancellationToken).ConfigureAwait(false);

				// A stop names the lines of its neighbours, too (Hauptbahnhof those of Hauptbahnhof Nord): then the next hub knows more.
				if (lines.FirstOrDefault(known => LineCourseService.SameLine(known.Name, line.Name)) is { } named
					&& await FindEndsAsync(line, hub, named.Mode, cancellationToken).ConfigureAwait(false)) return true;
			}
		}

		line.NotBefore = DateTimeOffset.UtcNow.AddMinutes(10);
		DiagnosticLog.Write($"[Estimate] line {line.Name}: no stop shows it");

		return false;
	}

	private async Task<bool> FindEndsAsync(Followed line, Location stop, TransitMode mode, CancellationToken cancellationToken)
	{
		DepartureBoard board;

		try
		{
			board = await departures.GetDeparturesAsync(
				new DepartureQuery { Stop = stop, Limit = 60, Modes = ModesOf(mode), TimeoutSeconds = Timeout }, cancellationToken).ConfigureAwait(false);
		}
		catch (Exception ex) when (ex is not ApiException { IsUnreachable: true } && !cancellationToken.IsCancellationRequested)
		{
			// A stop without departures (a depot) is an error to the service: the next one may know the line. A service that
			// cannot be reached has not said that nobody knows it: the next pass asks again.
			DiagnosticLog.Write($"[Estimate] line {line.Name}, departures at {stop.Name} failed: {ex.GetType().Name} {ex.Message}");

			return false;
		}

		if (board.Departures.FirstOrDefault(row => !row.IsCancelled && LineCourseService.SameLine(row.Line.Name, line.Name)) is not { } next) return false;

		RunDetail detail = await departures.GetRunDetailAsync(next, Timeout, cancellationToken).ConfigureAwait(false);
		IReadOnlyList<RunStop> run = RunCourse.Isolate(detail.Stops, next);

		if (run.Count < 2) return false;

		line.Course = LineCourseService.FromDetail(next, detail);
		AddEnd(line, run[0].Station, run[1].Station);
		AddEnd(line, run[^1].Station, run[^2].Station);

		return line.Ends.Count > 0;
	}
}
