using DDjourneys.Core.Models;
using Location = DDjourneys.Core.Models.Location;

namespace DDjourneys.Core.Services;

/// <summary>
/// Finds the whole run behind a journey leg. A passenger usually opens the vehicle page before the vehicle has reached
/// the boarding stop, and the leg itself only knows boarding to alighting, so a vehicle still on its way to the stop
/// would not fit its course. The departure monitor of the boarding stop knows the run before and after it: the departure
/// that is this leg (same line, same scheduled time) is looked up, and its run, whichever provider gave it, is the course.
/// </summary>
public sealed class LegRunResolver(DepartureService departures)
{
	/// <summary>How far the scheduled time of the departure may be from the leg's.</summary>
	public static readonly TimeSpan TimeTolerance = TimeSpan.FromSeconds(90);

	/// <summary>How far the time of an occurrence may be from the leg's: the pick and the anchor each
	/// allow 90 seconds, and their compounding is this.</summary>
	private static readonly TimeSpan SpanTolerance = TimeSpan.FromSeconds(180);

	/// <returns>The target with the full run, or null when no matching departure or no usable run was found.</returns>
	public async Task<TrackTarget?> ResolveAsync(JourneyLeg leg, string line, int timeoutSeconds,
		CancellationToken cancellationToken = default)
	{
		if (leg.ScheduledDeparture is not { } planned
			|| string.IsNullOrWhiteSpace(leg.From.Id)
			|| !departures.IsAvailable)
		{
			return null;
		}

		if (planned < DateTimeOffset.UtcNow && await ResolveByArrivalAsync(leg, line, timeoutSeconds, cancellationToken).ConfigureAwait(false) is { } riding) return riding;

		// A late vehicle whose planned time has gone is still on the board of now; the board of its own time comes after it.
		DateTimeOffset?[] times = planned < DateTimeOffset.UtcNow ? [null, planned - TimeSpan.FromMinutes(2)] : [planned - TimeSpan.FromMinutes(2)];
		Departure? departure = null;

		foreach (DateTimeOffset? time in times)
		{
			DepartureBoard board = await departures.GetDeparturesAsync(
				new DepartureQuery { Stop = leg.From.ToLocation(), Time = time, Limit = 30, TimeoutSeconds = timeoutSeconds },
				cancellationToken).ConfigureAwait(false);

			departure = Pick(board.Departures, leg, line);

			if (departure is not null) break;
		}

		if (departure is null) return null;

		RunDetail detail =
			await departures.GetRunDetailAsync(departure, timeoutSeconds, cancellationToken)
				.ConfigureAwait(false);

		return FromRun(detail.Stops, departure, leg, line, detail.Path);
	}

	/// <summary>
	/// The run of a ride that has begun: the boarding stop's board has dropped it, the one where the ride ends still expects
	/// it, live. Two vehicles of a line may arrive there in the same minute, so the run counts only when it served the
	/// boarding stop before.
	/// </summary>
	private async Task<TrackTarget?> ResolveByArrivalAsync(JourneyLeg leg, string line, int timeoutSeconds, CancellationToken cancellationToken)
	{
		if (leg.ScheduledArrival is not { } planned || string.IsNullOrWhiteSpace(leg.To.Id)) return null;

		DateTimeOffset from = planned - TimeSpan.FromMinutes(2);

		// No time asks for now: a late vehicle is still to come although its planned time has gone.
		DepartureBoard board = await departures.GetDeparturesAsync(
			new DepartureQuery { Stop = leg.To.ToLocation(), Time = from > DateTimeOffset.UtcNow ? from : null, IsArrival = true, Limit = 40, TimeoutSeconds = timeoutSeconds },
			cancellationToken).ConfigureAwait(false);

		string wanted = Normalize(line);

		foreach (Departure arrival in board.Departures
			.Where(row => row.IsArrival && Normalize(row.Line.Name) == wanted && (row.Scheduled - planned).Duration() <= TimeTolerance)
			.OrderBy(row => (row.Scheduled - planned).Duration()).Take(3))
		{
			RunDetail detail = await departures.GetRunDetailAsync(arrival, timeoutSeconds, cancellationToken).ConfigureAwait(false);

			if (FromRun(detail.Stops, arrival, leg, line, detail.Path) is { RideStart: >= 0 and var boards, Itinerary: { } stops } target
				&& (stops[boards].Scheduled - leg.ScheduledDeparture)?.Duration() <= SpanTolerance)
			{
				return target;
			}
		}

		return null;
	}

	/// <summary>
	/// The departure that is the leg: the same line at the same scheduled time. When several fit (two vehicles of a line
	/// within the tolerance), the one going to the leg's destination, then the closest in time.
	/// </summary>
	public static Departure? Pick(IReadOnlyList<Departure> candidates, JourneyLeg leg, string line)
	{
		if (leg.ScheduledDeparture is not { } planned) return null;

		string wanted = Normalize(line);
		string? destination = leg.Line?.Destination;

		return candidates
			.Where(
				departure => !departure.IsArrival
					&& Normalize(departure.Line.Name) == wanted
					&& (departure.Scheduled - planned).Duration() <= TimeTolerance)
			.OrderBy(departure => SameDestination(departure.Line.Destination, destination) ? 0 : 1)
			.ThenBy(departure => (departure.Scheduled - planned).Duration()).FirstOrDefault();
	}

	/// <summary>The target from a run's stops: those with a position, in travel order, with their real-time times.</summary>
	public static TrackTarget? FromRun(IReadOnlyList<RunStop> stops, Departure departure, JourneyLeg leg,
		string line, IReadOnlyList<(double Latitude, double Longitude)>? path = null)
	{
		IReadOnlyList<RunStop> run = RunCourse.Isolate(stops, departure);
		IReadOnlyList<CoursePoint> course = CoursePoint.Of(run);
		IReadOnlyList<CoursePoint> itinerary = CoursePoint.Of(stops);

		(int Start, int End)? ride = RideSpan(itinerary, leg);

		var target =
			new TrackTarget
			{
				Line = line,
				Mode = leg.Mode,
				Direction = leg.Line?.Destination ?? (departure.IsArrival ? run.Count > 0 ? run[^1].Station.Name : null : departure.Line.Destination),
				Course = course,
				Itinerary = itinerary,
				RideStart = ride?.Start ?? -1,
				RideEnd = ride?.End ?? -1,
				Path = path is { Count: > 1 } ? path : null,
				Run = Again(departure, run)
			};

		return target.IsUsable ? target : null;
	}

	/// <summary>
	/// The departure that names the run for as long as it is under way. The VVO forgets a departure once the vehicle has
	/// gone, but knows the run by its arrival at the last stop; TRIAS keeps the run's own reference.
	/// </summary>
	public static Departure Again(Departure departure, IReadOnlyList<RunStop> run) =>
		departure.ProviderData is not null || run.Count == 0 || run[^1] is not { Scheduled: { } arrives, Station.Id: { Length: > 0 } last } end
			? departure
			: new Departure
			{
				Id = departure.Id,
				StopId = last,
				// An arrival names its origin.
				Line = new TransitLine
				{
					Name = departure.Line.Name,
					Mode = departure.Line.Mode,
					Operator = departure.Line.Operator,
					Destination = run[0].Station.Name,
					DirectionId = departure.Line.DirectionId
				},
				Scheduled = arrives,
				Realtime = end.Realtime,
				IsArrival = true
			};

	/// <summary>The target with the times of now; the same one when it cannot be asked for or the answer is another run's.</summary>
	public async Task<TrackTarget> RefreshAsync(TrackTarget target, int timeoutSeconds, CancellationToken cancellationToken = default)
	{
		if (target.Run is not { } run) return target;

		IReadOnlyList<RunStop> stops = await departures.GetRunAsync(run, timeoutSeconds, cancellationToken).ConfigureAwait(false);
		Dictionary<(string, DateTimeOffset), DateTimeOffset> times = [];

		foreach (RunStop stop in stops)
		{
			if (stop is { Scheduled: { } plan, Realtime: { } real }) times[(stop.Station.Id, plan)] = real;
		}

		CoursePoint Now(CoursePoint point) =>
			point is { Id: { } id, Scheduled: { } plan } && times.TryGetValue((id, plan), out DateTimeOffset real) ? point with { Time = real } : point;

		return times.Count == 0 ? target : target with
		{
			Course = [.. target.Course.Select(Now)],
			Itinerary = target.Itinerary is { } itinerary ? [.. itinerary.Select(Now)] : null,
			Run = Again(run, RunCourse.Isolate(stops, run))
		};
	}

	/// <summary>
	/// Where the passenger's ride sits in the itinerary: the boarding stop at the leg's departure time to
	/// the alighting stop after it. Null when the itinerary does not contain the leg's stops.
	/// </summary>
	private static (int Start, int End)? RideSpan(IReadOnlyList<CoursePoint> points, JourneyLeg leg)
	{
		int board = Occurrence(points, leg.From, leg.ScheduledDeparture, 0);

		if (board < 0) return null;

		int alight = Occurrence(points, leg.To, leg.ScheduledArrival, board + 1);

		return alight > board ? (board, alight) : null;
	}

	/// <summary>
	/// The occurrence of the stop from <paramref name="start"/> whose time is the wanted one — the
	/// anchor's own minute. Without a time to compare, or when none matches, the first occurrence at all
	/// (a loop may pass a stop twice).
	/// </summary>
	private static int Occurrence(IReadOnlyList<CoursePoint> points, Station stop, DateTimeOffset? time,
		int start)
	{
		int first = -1;

		for (int index = Math.Max(0, start); index < points.Count; index++)
		{
			CoursePoint point = points[index];

			if (!SameStop(point, stop)) continue;

			first = first < 0 ? index : first;

			if (point.Time is { } at
				&& time is { } wanted
				&& Math.Abs((at - wanted).TotalSeconds) <= SpanTolerance.TotalSeconds)
			{
				return index;
			}
		}

		return first;
	}

	/// <summary>By stop id when both carry one (the VVO forms agree), else by name.</summary>
	private static bool SameStop(CoursePoint point, Station stop) =>
		!string.IsNullOrEmpty(point.Id) && !string.IsNullOrEmpty(stop.Id)
			? string.Equals(point.Id, stop.Id, StringComparison.OrdinalIgnoreCase)
			: string.Equals(point.Name, stop.Name, StringComparison.OrdinalIgnoreCase);

	private static string Normalize(string? text) =>
		string.Concat((text ?? string.Empty).Where(character => !char.IsWhiteSpace(character))).ToUpperInvariant();

	private static bool SameDestination(string? a, string? b) =>
		!string.IsNullOrWhiteSpace(a)
		&& !string.IsNullOrWhiteSpace(b)
		&& (a.Contains(b, StringComparison.CurrentCultureIgnoreCase)
			|| b.Contains(a, StringComparison.CurrentCultureIgnoreCase));
}
