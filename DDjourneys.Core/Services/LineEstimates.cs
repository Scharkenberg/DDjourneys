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

	private const int Timeout = 12;

	private readonly List<Followed> _lines = [];

	/// <summary>One line and what is known about it.</summary>
	private sealed class Followed(string name)
	{
		public string Name { get; } = name;
		public Dictionary<string, Station> Ends { get; } = new(StringComparer.Ordinal);

		/// <summary>Ends where no run of the line ended the last time.</summary>
		public HashSet<string> Quiet { get; } = new(StringComparer.Ordinal);

		public Dictionary<string, Pattern> Patterns { get; } = new(StringComparer.Ordinal);
		public Dictionary<string, Known> Runs { get; } = new(StringComparer.Ordinal);
		public LineCourse? Course { get; set; }
		public int Pass { get; set; }

		/// <summary>No stop shows the line now: they are not asked again before this.</summary>
		public DateTimeOffset NotBefore { get; set; }
	}

	/// <summary>What all runs with the same stops share. One that goes on from here is told by the board of its last stop alone.</summary>
	private sealed record Pattern(IReadOnlyList<(double Latitude, double Longitude)> Path, RunTrack Plan, bool GoesOn);

	/// <param name="Asked">When the run was asked for its own times; default while it goes by the timetable of its pattern.</param>
	private sealed record Known(EstimatedRun Run, DateTimeOffset Asked);

	private sealed record Arrival(string Key, string Pattern, Departure Row);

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
		Runs = [.. _lines.SelectMany(followed => followed.Runs.Values).Select(known => known.Run)];
		Courses = [.. _lines.Select(followed => followed.Course).OfType<LineCourse>()];
	}

	private async Task UpdateAsync(Followed line, CancellationToken cancellationToken)
	{
		if (line.Ends.Count == 0 && !await FindEndsAsync(line, cancellationToken).ConfigureAwait(false)) return;

		DateTimeOffset now = DateTimeOffset.UtcNow;

		// An end where no run ends (a run that starts at the depot begins at any stop) is asked again only now and then.
		HashSet<string> asked = [];

		if (line.Pass++ % 5 != 0) asked.UnionWith(line.Quiet);

		// A run from an end not known yet adds that end, which is asked in the same pass.
		while (true)
		{
			Station[] open = [.. line.Ends.Values.Where(end => !asked.Contains(end.Id))];

			if (open.Length == 0) break;

			asked.UnionWith(open.Select(end => end.Id));

			Arrival[]?[] boards = await Task.WhenAll(open.Select(end => ArrivalsAsync(end, line, cancellationToken))).ConfigureAwait(false);

			Arrival[] arrivals = [.. boards.OfType<Arrival[]>().SelectMany(board => board).DistinctBy(arrival => arrival.Key)];

			// One run of each pattern first: it brings the way, and tells how long before its arrival a run sets out.
			await AskAsync(line, [.. arrivals.Where(arrival => !arrival.Row.IsCancelled && !line.Patterns.ContainsKey(arrival.Pattern)).DistinctBy(arrival => arrival.Pattern)],
				cancellationToken).ConfigureAwait(false);

			for (int i = 0; i < open.Length; i++)
			{
				if (boards[i] is not { } board) continue;

				if (Array.TrueForAll(board, arrival => line.Patterns.GetValueOrDefault(arrival.Pattern) is { GoesOn: true })) line.Quiet.Add(open[i].Id);
				else line.Quiet.Remove(open[i].Id);
			}

			List<(Arrival Arrival, DateTimeOffset Asked)> again = [];

			foreach (Arrival arrival in arrivals)
			{
				if (arrival.Row.IsCancelled)
				{
					line.Runs.Remove(arrival.Key);

					continue;
				}

				if (!line.Patterns.TryGetValue(arrival.Pattern, out Pattern? pattern) || pattern.GoesOn) continue;

				if (!line.Runs.TryGetValue(arrival.Key, out Known? known))
				{
					if (arrival.Row.Effective - (pattern.Plan.End - pattern.Plan.Start) > now + Every) continue;

					line.Runs[arrival.Key] = known = new Known(RunOf(arrival, pattern.Plan), default);
				}

				// What the board says now against when the run was last known to arrive.
				if (known.Asked == default) known.Run.Follow(pattern.Plan, pattern.Plan.Stops.Count - 1, arrival.Row);
				else known.Run.Follow(arrival.Row.Effective - known.Run.Arrives);

				known.Run.Departure = arrival.Row;

				if (now - known.Asked > Every / 2) again.Add((arrival, known.Asked));
			}

			// The latest first: a punctual one is where the timetable has it.
			await AskAsync(line, [.. again.OrderBy(item => item.Asked).ThenByDescending(item => item.Arrival.Row.Delay?.Duration()).Take(Again)
				.Select(item => item.Arrival)], cancellationToken).ConfigureAwait(false);
		}

		foreach (string over in line.Runs.Where(known => known.Value.Run.End + TimeSpan.FromMinutes(1) < now).Select(known => known.Key).ToArray())
		{
			line.Runs.Remove(over);
		}

		DiagnosticLog.Write($"[Estimate] line {line.Name}: {line.Runs.Count} runs, {asked.Count} of {line.Ends.Count} ends asked");
	}

	/// <summary>A board without what is of no use here: more of the line fits on it.</summary>
	private static ModeFilter ModesOf(TransitMode? mode) => mode switch
	{
		TransitMode.Tram => ModeFilter.Tram,
		TransitMode.SuburbanRail => ModeFilter.SuburbanRailway,
		TransitMode.RegionalTrain => ModeFilter.Train,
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
			.Select(row => (Pattern: $"{end.Id}|{(row.ProviderData is null ? row.Id : row.Line.Name)}|{row.Line.Destination}", Row: row))
			.Select(item => new Arrival($"{item.Pattern}|{item.Row.Scheduled.UtcTicks}", item.Pattern, item.Row))];
	}

	/// <summary>Asks for the runs, a few at a time: with the way where their pattern is new, else only for the times.</summary>
	private async Task AskAsync(Followed line, Arrival[] arrivals, CancellationToken cancellationToken)
	{
		foreach (Arrival[] some in arrivals.Chunk(4))
		{
			RunDetail?[] answers = await Task.WhenAll(some.Select(arrival =>
				RunAsync(arrival.Row, !line.Patterns.ContainsKey(arrival.Pattern), cancellationToken))).ConfigureAwait(false);

			for (int i = 0; i < some.Length; i++)
			{
				if (answers[i] is { } detail) Take(line, some[i], detail);
			}
		}
	}

	private async Task<RunDetail?> RunAsync(Departure row, bool way, CancellationToken cancellationToken)
	{
		try
		{
			return way
				? await departures.GetRunDetailAsync(row, Timeout, cancellationToken).ConfigureAwait(false)
				: new RunDetail(await departures.GetRunAsync(row, Timeout, cancellationToken).ConfigureAwait(false));
		}
		catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
		{
			DiagnosticLog.Write($"[Estimate] a run of line {row.Line.Name} failed: {ex.Message}");

			return null;
		}
	}

	private static void Take(Followed line, Arrival arrival, RunDetail detail)
	{
		IReadOnlyList<RunStop> stops = RunCourse.Isolate(detail.Stops, arrival.Row.Scheduled);
		IReadOnlyList<CoursePoint> course = CoursePoint.Of(stops);

		if (!line.Patterns.TryGetValue(arrival.Pattern, out Pattern? pattern))
		{
			if (RunTrack.Plan(course, detail.Path) is not { } plan) return;

			line.Patterns[arrival.Pattern] = pattern = new Pattern(detail.Path, plan,
				plan.Stops[^1].Scheduled - arrival.Row.Scheduled >= TimeSpan.FromMinutes(1));
			AddEnd(line, stops[0].Station);
			AddEnd(line, stops[^1].Station);
		}

		if (pattern.GoesOn || RunTrack.Create(course, pattern.Path, DateTimeOffset.UtcNow) is not { } track) return;

		EstimatedRun run = line.Runs.TryGetValue(arrival.Key, out Known? known) ? known.Run : RunOf(arrival, track);

		run.Follow(track, TimeSpan.Zero);
		line.Runs[arrival.Key] = new Known(run, DateTimeOffset.UtcNow);
	}

	private static EstimatedRun RunOf(Arrival arrival, RunTrack way) =>
		new(arrival.Key, arrival.Row.Line.Name, way) { Direction = way.Stops[^1].Name, Departure = arrival.Row };

	private static void AddEnd(Followed line, Station end)
	{
		if (line.Ends.Count - line.Quiet.Count < MostEnds && !string.IsNullOrWhiteSpace(end.Id)) line.Ends.TryAdd(end.Id, end);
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
		DepartureBoard board = await departures.GetDeparturesAsync(
			new DepartureQuery { Stop = stop, Limit = 60, Modes = ModesOf(mode), TimeoutSeconds = Timeout }, cancellationToken).ConfigureAwait(false);

		if (board.Departures.FirstOrDefault(row => !row.IsCancelled && LineCourseService.SameLine(row.Line.Name, line.Name)) is not { } next) return false;

		RunDetail detail = await departures.GetRunDetailAsync(next, Timeout, cancellationToken).ConfigureAwait(false);
		IReadOnlyList<RunStop> run = RunCourse.Isolate(detail.Stops, next.Scheduled);

		if (run.Count < 2) return false;

		line.Course = LineCourseService.FromDetail(next, detail);
		AddEnd(line, run[0].Station);
		AddEnd(line, run[^1].Station);

		return line.Ends.Count > 0;
	}
}
