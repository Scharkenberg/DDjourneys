using DDjourneys.Core.Models;

namespace DDjourneys.Core.Tracking.Live;

/// <summary>Where a run should be: the point, how far along its way, and the stop it comes to next.</summary>
public readonly record struct RunPlace(double Latitude, double Longitude, double Meters, int Next);

/// <summary>
/// A run as a way through the city by the clock: its stops with their times, laid along the real line of the route.
/// It answers where the vehicle should be at a moment (standing at a stop, or between two with a gentle start and
/// stop), and how far a reported position is ahead of or behind that. Pure and immutable; no request, no clock of its own.
/// </summary>
public sealed class RunTrack
{
	/// <summary>How long a vehicle stands at an ordinary stop.</summary>
	private const double Dwell = 20;

	/// <summary>Slower than this between two stops (m/s) nobody drives: the rest of the time it stands at the stop.</summary>
	private const double Crawl = 3;

	/// <summary>Seconds a vehicle takes to get up to speed, and to come to a stand.</summary>
	private const double Ramp = 10;

	/// <summary>A stop farther from the route's line than this belongs to another line: the stops themselves are the way then.</summary>
	private const double MaxOffPath = 150;

	/// <summary>How long before its start a vehicle waits at the first stop, and stays at the last one.</summary>
	private const double Waits = 60;

	private readonly double[] _x;
	private readonly double[] _y;
	private readonly double[] _along;
	private readonly double[] _at;
	private readonly double[] _meters;
	private readonly double _east;

	private RunTrack(IReadOnlyList<CoursePoint> stops, (double Latitude, double Longitude)[] way, double[] at)
	{
		Stops = stops;
		_at = at;
		_east = 111_320 * Math.Cos(way[0].Latitude * Math.PI / 180);
		_x = [.. way.Select(point => point.Longitude * _east)];
		_y = [.. way.Select(point => point.Latitude * North)];
		_along = new double[way.Length];

		for (int i = 1; i < way.Length; i++) _along[i] = _along[i - 1] + double.Hypot(_x[i] - _x[i - 1], _y[i] - _y[i - 1]);

		_meters = new double[stops.Count];
	}

	private const double North = 110_540;

	/// <summary>The stops that have a time, in travel order.</summary>
	public IReadOnlyList<CoursePoint> Stops { get; }

	public DateTimeOffset Start => Stamp(_at[0]);

	public DateTimeOffset End => Stamp(_at[^1]);

	/// <summary>When the run is at the stop with this index.</summary>
	public DateTimeOffset TimeAt(int stop) => Stamp(_at[stop]);

	/// <summary>
	/// The way of a run, or null when fewer than two stops have a time. <paramref name="now"/>: the service forgets the
	/// delay of a stop that is behind and names its planned time again; such a stop takes the delay of the stop after it.
	/// </summary>
	public static RunTrack? Create(IReadOnlyList<CoursePoint> course, IReadOnlyList<(double Latitude, double Longitude)>? path = null,
		DateTimeOffset? now = null)
	{
		CoursePoint[] stops = [.. course.Where(stop => stop.Time is not null)];

		if (stops.Length < 2) return null;

		double[] at = Times(stops, now);
		RunTrack? track = null;

		if (path is { Count: > 1 })
		{
			track = new RunTrack(stops, [.. path], at);

			if (!track.LayStops()) track = null;
		}

		if (track is null)
		{
			track = new RunTrack(stops, [.. stops.Select(stop => (stop.Latitude, stop.Longitude))], at);
			track._along.CopyTo(track._meters, 0);
		}

		return track;
	}

	/// <summary>The way by the timetable alone, for the other runs that drive it: a delay is each run's own.</summary>
	public static RunTrack? Plan(IReadOnlyList<CoursePoint> course, IReadOnlyList<(double Latitude, double Longitude)>? path) =>
		Create([.. course.Select(stop => stop with { Time = stop.Scheduled ?? stop.Time })], path);

	/// <summary>
	/// The part of a path between the first and the last of these stops, found stop after stop: a line that comes through a
	/// street twice is cut where this run is. Null when the path does not follow the stops.
	/// </summary>
	public static IReadOnlyList<(double Latitude, double Longitude)>? Cut(IReadOnlyList<(double Latitude, double Longitude)>? path, IReadOnlyList<CoursePoint> stops)
	{
		if (path is not { Count: > 1 } || stops.Count < 2) return null;

		var track = new RunTrack([.. stops], [.. path], new double[stops.Count]);

		if (!track.LayStops()) return null;

		double from = track._meters[0], to = track._meters[^1];

		return to <= from ? null : (List<(double, double)>)[track.PointAt(from), .. path.Where((_, i) => track._along[i] > from && track._along[i] < to), track.PointAt(to)];
	}

	/// <summary>Where the run is at the moment; null before it starts and after it has ended.</summary>
	public RunPlace? Place(DateTimeOffset moment)
	{
		double now = Seconds(moment);

		if (now < _at[0] - Waits || now > _at[^1] + Waits) return null;

		int next = 1;

		while (next < _at.Length - 1 && _at[next] <= now) next++;

		(double leaves, double travels) = Leg(next);
		double share = travels <= 0 ? (now < _at[next] ? 0 : 1) : Driven((now - leaves) / travels, travels);
		double meters = _meters[next - 1] + (_meters[next] - _meters[next - 1]) * share;
		(double latitude, double longitude) = PointAt(meters);

		return new RunPlace(latitude, longitude, meters, next);
	}

	/// <summary>The point of the way this many metres from its beginning.</summary>
	public (double Latitude, double Longitude) PointAt(double meters)
	{
		int index = Array.BinarySearch(_along, meters);

		if (index < 0) index = ~index;

		index = Math.Clamp(index, 1, _along.Length - 1);

		double length = _along[index] - _along[index - 1];
		double part = length <= 0 ? 0 : Math.Clamp((meters - _along[index - 1]) / length, 0, 1);

		return ((_y[index - 1] + (_y[index] - _y[index - 1]) * part) / North, (_x[index - 1] + (_x[index] - _x[index - 1]) * part) / _east);
	}

	/// <summary>
	/// How much later than expected a vehicle was where it reported itself (negative: earlier); null when the place is
	/// not on this way, or the vehicle was there at quite another time (another run, or the other direction).
	/// </summary>
	public TimeSpan? OffsetOf(double latitude, double longitude, DateTimeOffset reported)
	{
		double x = longitude * _east, y = latitude * North, moment = Seconds(reported);
		double best = double.MaxValue, offset = 0;

		for (int next = 1; next < _at.Length; next++)
		{
			(double leaves, double travels) = Leg(next);

			// Another part of the way by the clock cannot be it, however near it lies.
			if (moment < _at[next - 1] - MaxOffset || moment > _at[next] + MaxOffset) continue;

			(double distance, double meters) = Nearest(x, y, _meters[next - 1], _meters[next]);

			if (distance > RunMatcher.MaxOffCourseMeters) continue;

			double length = _meters[next] - _meters[next - 1];
			double expected = length <= 0 ? _at[next] : leaves + travels * ((meters - _meters[next - 1]) / length);

			// Standing at the stop is no delay.
			double late = meters <= _meters[next - 1] + 20 && moment >= _at[next - 1] && moment <= leaves ? 0 : moment - expected;

			if (Math.Abs(late) <= MaxOffset && Math.Abs(late) + distance * 0.5 is var score && score < best)
			{
				best = score;
				offset = late;
			}
		}

		return best == double.MaxValue ? null : TimeSpan.FromSeconds(offset);
	}

	private static readonly double MaxOffset = RunMatcher.MaxTimeDifference.TotalSeconds;

	/// <summary>When the vehicle leaves for the stop, and how long it drives there.</summary>
	private (double Leaves, double Travels) Leg(int next)
	{
		double time = _at[next] - _at[next - 1];
		double travels = Math.Min(time - Math.Min(Dwell, time / 3), (_meters[next] - _meters[next - 1]) / Crawl);

		return (_at[next] - travels, travels);
	}

	/// <summary>The share of the way covered after a share of the time: up to speed, steady, down again.</summary>
	private static double Driven(double part, double seconds)
	{
		if (part <= 0) return 0;
		if (part >= 1) return 1;

		double ramp = Math.Min(0.4, Ramp / seconds);
		double full = 2 * ramp * (1 - ramp);

		return part < ramp ? part * part / full : part > 1 - ramp ? 1 - (1 - part) * (1 - part) / full : (part - ramp / 2) / (1 - ramp);
	}

	/// <summary>Finds every stop on the line, one after the other; false when the line is not this run's.</summary>
	private bool LayStops()
	{
		double from = 0;

		for (int i = 0; i < Stops.Count; i++)
		{
			double x = Stops[i].Longitude * _east, y = Stops[i].Latitude * North;

			// Not farther ahead than a way with detours can be: the same street may come again on the way back.
			double reach = i == 0 ? _along[^1] : from + 400
				+ 3 * GeoMath.DistanceMeters(Stops[i - 1].Latitude, Stops[i - 1].Longitude, Stops[i].Latitude, Stops[i].Longitude);
			(double distance, double meters) = Nearest(x, y, from, Math.Min(reach, _along[^1]), 0.05);

			if (distance > MaxOffPath) return false;

			_meters[i] = from = meters;
		}

		return true;
	}

	/// <summary>The nearest point of a stretch of the way; <paramref name="ahead"/> makes a point farther ahead count as farther off.</summary>
	private (double Distance, double Meters) Nearest(double x, double y, double from, double to, double ahead = 0)
	{
		double best = double.MaxValue, distance = double.MaxValue, meters = from;
		int index = Array.BinarySearch(_along, from);

		for (index = Math.Max(1, index < 0 ? ~index : index); index < _along.Length && _along[index - 1] <= to; index++)
		{
			double dx = _x[index] - _x[index - 1], dy = _y[index] - _y[index - 1], length = _along[index] - _along[index - 1];
			double at = length <= 0 ? 0 : ((x - _x[index - 1]) * dx + (y - _y[index - 1]) * dy) / length;

			at = Math.Clamp(at, Math.Clamp(from - _along[index - 1], 0, length), Math.Clamp(to - _along[index - 1], 0, length));

			double part = length <= 0 ? 0 : at / length;
			double off = double.Hypot(x - _x[index - 1] - dx * part, y - _y[index - 1] - dy * part);

			if (off + (_along[index - 1] + at - from) * ahead is var score && score < best)
			{
				best = score;
				distance = off;
				meters = _along[index - 1] + at;
			}
		}

		return (distance, meters);
	}

	/// <summary>The times as seconds that never go back.</summary>
	private static double[] Times(CoursePoint[] stops, DateTimeOffset? now)
	{
		var at = new double[stops.Length];

		for (int i = 0; i < stops.Length; i++) at[i] = Seconds(stops[i].Time!.Value);

		if (now is { } moment)
		{
			for (int i = stops.Length - 2; i >= 0; i--)
			{
				if (stops[i].Scheduled is { } plan && stops[i].Time == plan && plan <= moment
					&& stops[i + 1].Scheduled is { } following && at[i + 1] - Seconds(following) is >= 60 and var late)
				{
					at[i] += late;
				}
			}
		}

		for (int i = 1; i < at.Length; i++) at[i] = Math.Max(at[i], at[i - 1]);

		// A service that tells whole minutes cuts the seconds off (checked against the VVO's exact times): the middle of the
		// minute is the best guess, and stops of the same minute share it.
		if (Array.TrueForAll(at, static time => time % 60 == 0))
		{
			for (int first = 0, last; first < at.Length; first = last)
			{
				for (last = first + 1; last < at.Length && at[last] == at[first];) last++;

				double minute = at[first];

				for (int i = first; i < last; i++) at[i] = minute + 60 * (i - first + 0.5) / (last - first);
			}
		}

		return at;
	}

	private static double Seconds(DateTimeOffset time) => time.ToUnixTimeMilliseconds() / 1000d;

	private static DateTimeOffset Stamp(double seconds) => DateTimeOffset.FromUnixTimeMilliseconds((long)(seconds * 1000));
}
