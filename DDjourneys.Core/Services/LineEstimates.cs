using DDjourneys.Core.Diagnostics;
using DDjourneys.Core.Models;
using DDjourneys.Core.Providers;
using DDjourneys.Core.Providers.Vvo;
using DDjourneys.Core.Tracking.Live;

namespace DDjourneys.Core.Services;

/// <summary>
/// Every vehicle of chosen lines by the clock. The arrival boards of a line's ends (one small request each) list all
/// runs on their way there; each run is asked for once for its own times and then again in turns, so a line costs
/// about 60 KB a minute. The ends come from the runs themselves: where one starts is an end to ask at, too.
/// </summary>
public sealed class LineEstimates(DepartureService departures, NetworkService network, LineIndex index, ProviderRegistry providers)
{
	/// <summary>How often the page asks.</summary>
	public static readonly TimeSpan Every = TimeSpan.FromSeconds(60);

	/// <summary>Lines asked for at most: a filter is for the few lines one waits for.</summary>
	public const int MostLines = 5;

	/// <summary>Ends of one line, short runs included.</summary>
	private const int MostEnds = 6;

	/// <summary>Runs asked for again per pass; the others follow the delay their board says.</summary>
	private const int Again = 4;

	private const int Timeout = 12;

	private readonly List<Followed> _lines = [];

	/// <summary>One line and what is known about it.</summary>
	private sealed class Followed(string name)
	{
		public string Name { get; } = name;
		public Dictionary<string, Station> Ends { get; } = new(StringComparer.Ordinal);

		/// <summary>Ends where nothing of the line arrived the last time.</summary>
		public HashSet<string> Quiet { get; } = new(StringComparer.Ordinal);

		public Dictionary<string, Pattern> Patterns { get; } = new(StringComparer.Ordinal);
		public Dictionary<string, Known> Runs { get; } = new(StringComparer.Ordinal);
		public LineCourse? Course { get; set; }
		public int Pass { get; set; }

		/// <summary>No hub names the line: they are not asked again.</summary>
		public bool IsUnknown { get; set; }
	}

	/// <summary>What all runs with the same stops share.</summary>
	private sealed record Pattern(IReadOnlyList<(double Latitude, double Longitude)> Path, TimeSpan Lasts);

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
				DiagnosticLog.Write($"[Estimate] line {line.Name} failed: {ex.Message}");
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

		// An end where nothing arrives (a run that starts at the depot) is asked again only now and then.
		HashSet<string> asked = [];

		if (line.Pass++ % 5 != 0) asked.UnionWith(line.Quiet);

		// A run from an end not known yet adds that end, which is asked in the same pass.
		while (true)
		{
			Station[] open = [.. line.Ends.Values.Where(end => !asked.Contains(end.Id))];

			if (open.Length == 0) break;

			asked.UnionWith(open.Select(end => end.Id));

			Arrival[][] boards = await Task.WhenAll(open.Select(end => ArrivalsAsync(end, line, cancellationToken))).ConfigureAwait(false);

			for (int i = 0; i < open.Length; i++)
			{
				if (boards[i].Length == 0) line.Quiet.Add(open[i].Id);
				else line.Quiet.Remove(open[i].Id);
			}

			Arrival[] arrivals = [.. boards.SelectMany(board => board).DistinctBy(arrival => arrival.Key)];

			// One run of each pattern first: it brings the way, and tells how long before its arrival a run sets out.
			await AskAsync(line, [.. arrivals.Where(arrival => !line.Patterns.ContainsKey(arrival.Pattern)).DistinctBy(arrival => arrival.Pattern)],
				cancellationToken).ConfigureAwait(false);

			List<Arrival> due = [];
			List<(Arrival Arrival, DateTimeOffset Asked)> again = [];

			foreach (Arrival arrival in arrivals)
			{
				if (line.Runs.TryGetValue(arrival.Key, out Known? known))
				{
					// What the board says now against when the run was last known to arrive.
					known.Run.Follow(arrival.Row.Effective - known.Run.Arrives);
					known.Run.Departure = arrival.Row;

					if (now - known.Asked > Every / 2) again.Add((arrival, known.Asked));
				}
				else if (line.Patterns.TryGetValue(arrival.Pattern, out Pattern? pattern) && arrival.Row.Effective - pattern.Lasts <= now + Every)
				{
					due.Add(arrival);
				}
			}

			await AskAsync(line, [.. due, .. again.OrderBy(item => item.Asked).Take(Again).Select(item => item.Arrival)], cancellationToken).ConfigureAwait(false);
		}

		foreach (string over in line.Runs.Where(known => known.Value.Run.End + TimeSpan.FromMinutes(1) < now).Select(known => known.Key).ToArray())
		{
			line.Runs.Remove(over);
		}

		DiagnosticLog.Write($"[Estimate] line {line.Name}: {line.Runs.Count} runs, {asked.Count} of {line.Ends.Count} ends asked");
	}

	/// <summary>What of the line arrives at one of its ends.</summary>
	private async Task<Arrival[]> ArrivalsAsync(Station end, Followed line, CancellationToken cancellationToken)
	{
		DepartureBoard board = await departures.GetDeparturesAsync(
			new DepartureQuery
			{
				Stop = end.ToLocation(),
				IsArrival = true,
				Limit = 60,
				Modes = line.Course?.Mode switch
				{
					TransitMode.Tram => ModeFilter.Tram,
					TransitMode.SuburbanRail => ModeFilter.SuburbanRailway,
					_ => ModeFilter.All
				},
				TimeoutSeconds = Timeout
			},
			cancellationToken).ConfigureAwait(false);

		// The same course from the same origin (an arrival names it) to the same end: the same stops with the same gaps.
		return [.. board.Departures.Where(row => !row.IsCancelled && LineCourseService.SameLine(row.Line.Name, line.Name))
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
		IReadOnlyList<(double Latitude, double Longitude)>? path = line.Patterns.TryGetValue(arrival.Pattern, out Pattern? pattern) ? pattern.Path : detail.Path;

		if (RunTrack.Create(CoursePoint.Of(stops), path, DateTimeOffset.UtcNow) is not { } track) return;

		line.Patterns[arrival.Pattern] = new Pattern(path ?? [], track.End - track.Start);
		AddEnd(line, stops[0].Station);

		if (line.Runs.TryGetValue(arrival.Key, out Known? known)) known.Run.Follow(track, TimeSpan.Zero);

		line.Runs[arrival.Key] = new Known(
			known?.Run ?? new EstimatedRun(arrival.Key, arrival.Row.Line.Name, track) { Direction = track.Stops[^1].Name, Departure = arrival.Row },
			DateTimeOffset.UtcNow);
	}

	private static void AddEnd(Followed line, Station end)
	{
		if (line.Ends.Count < MostEnds && !string.IsNullOrWhiteSpace(end.Id)) line.Ends.TryAdd(end.Id, end);
	}

	/// <summary>The two ends of the line, from one run at a stop it is known to serve.</summary>
	private async Task<bool> FindEndsAsync(Followed line, CancellationToken cancellationToken)
	{
		if (await FindStopAsync(line, cancellationToken).ConfigureAwait(false) is not { } stop)
		{
			DiagnosticLog.Write($"[Estimate] line {line.Name}: no stop known");

			return false;
		}

		DepartureBoard board = await departures.GetDeparturesAsync(
			new DepartureQuery { Stop = stop.ToLocation(), Limit = 60, TimeoutSeconds = Timeout }, cancellationToken).ConfigureAwait(false);

		if (board.Departures.FirstOrDefault(row => !row.IsCancelled && LineCourseService.SameLine(row.Line.Name, line.Name)) is not { } next) return false;

		RunDetail detail = await departures.GetRunDetailAsync(next, Timeout, cancellationToken).ConfigureAwait(false);
		IReadOnlyList<RunStop> run = RunCourse.Isolate(detail.Stops, next.Scheduled);

		if (run.Count < 2) return false;

		line.Course = LineCourseService.FromDetail(next, detail);
		AddEnd(line, run[0].Station);
		AddEnd(line, run[^1].Station);

		return line.Ends.Count > 0;
	}

	/// <summary>A stop of the line: where the app saw it last, else the first of the city's hubs that names it.</summary>
	private async Task<Station?> FindStopAsync(Followed line, CancellationToken cancellationToken)
	{
		string provider = providers.SelectedId;

		Station? Seen() => index.Search(provider, line.Name).FirstOrDefault(known => LineCourseService.SameLine(known.Name, line.Name))?.SeenAt;

		if (Seen() is { } seen) return seen;

		if (provider != VvoProviderInfo.Id || line.IsUnknown) return null;

		foreach ((string id, string hub) in VvoProviderInfo.Hubs)
		{
			// The answer goes into the index.
			await network.GetStopLinesAsync(new Location { Id = id, ProviderId = provider, Name = hub, Place = "Dresden", Kind = PlaceKind.Stop },
				cancellationToken: cancellationToken).ConfigureAwait(false);

			if (Seen() is { } found) return found;
		}

		line.IsUnknown = true;

		return null;
	}
}
