namespace DDjourneys.Core.Models;

/// <summary>
/// Works on the stops a provider returns for a run. The VVO answer is a sliding window over chained journeys
/// of the same vehicle, and its "Previous/Current/Next" is relative to the queried stop, not to the vehicle.
/// </summary>
public static class RunCourse
{
	/// <summary>A wait between two consecutive stops that reaches this, and four times the ride's own
	/// median gap, is the seam between two chained journeys: the vehicle turns at a terminus, deadheads
	/// or lays over at a depot.</summary>
	private static readonly TimeSpan MinSeamWait = TimeSpan.FromMinutes(4);

	private static readonly int SeamMultiple = 4;

	/// <summary>A wait this long ends the search for the stop the row names: what comes later is another journey.</summary>
	private static readonly TimeSpan Layover = TimeSpan.FromMinutes(15);

	/// <summary>Less than this between two entries of one stop is a change of platform on the way, not a turn.</summary>
	private static readonly TimeSpan Platforms = TimeSpan.FromMinutes(2);

	/// <summary>How many stops on either side of a stop served twice are compared to tell a turn from the way through.</summary>
	private const int Looking = 15;

	/// <summary>A loop at a terminus has at most this many stops of its own.</summary>
	private const int MostLoop = 3;

	/// <summary>
	/// The stops of the one journey around the queried stop: the entry marked Current whose scheduled time is that of
	/// <paramref name="row"/>. Returns the list unchanged when it cannot be found.
	/// </summary>
	public static IReadOnlyList<RunStop> Isolate(IReadOnlyList<RunStop> stops, Departure? row) =>
		Locate(stops, row) is { } found ? [.. stops.Skip(found.Start).Take(found.End - found.Start + 1)] : stops;

	/// <summary>
	/// The span <see cref="Isolate"/> cuts to, as indices into the list. The row says where the journey ends (a departure:
	/// its destination) or starts (an arrival: its origin). Where no stop has that name, and at the other end, the journey
	/// ends where the vehicle turns round: the same stop twice in a row, the way it came driven back, a planned time that
	/// jumps back, or a wait far beyond the rhythm of the ride (a trip into the depot has no stop pattern at its seam).
	/// Null when the anchor cannot be found or the span would hold less than two stops.
	/// </summary>
	public static (int Start, int End)? Locate(IReadOnlyList<RunStop> stops, Departure? row)
	{
		bool arrival = row?.IsArrival == true;
		int anchor = -1;

		// A terminus stands there twice, once for each journey: a departure is the later one, an arrival the first.
		for (int i = 0; i < stops.Count; i++)
		{
			if (stops[i].Position != RunPosition.Current || stops[i].Scheduled is not { } at || row is null) continue;
			if ((at - row.Scheduled).Duration() >= TimeSpan.FromSeconds(90)) continue;
			if (anchor >= 0 && (arrival || Id(anchor) != Id(i))) break;

			anchor = i;
		}

		for (int i = 0; anchor < 0 && i < stops.Count; i++)
		{
			if (stops[i].Position == RunPosition.Current) anchor = i;
		}

		if (anchor < 0) return null;

		// The rhythm of the ride: the median of the gaps between the stops.
		double[] gaps = [.. Enumerable.Range(0, stops.Count - 1).Select(Gap).OfType<TimeSpan>().Select(gap => gap.TotalMinutes).Where(gap => gap >= 0).Order()];
		TimeSpan rest = gaps.Length == 0 ? TimeSpan.MaxValue : TimeSpan.FromMinutes(Math.Max(gaps[gaps.Length / 2] * SeamMultiple, MinSeamWait.TotalMinutes));

		int start = anchor;

		while (start > 0 && !Seam(start - 1) && !(TurnsBefore(start) && (start < anchor || !arrival))) start--;

		int end = arrival ? Math.Max(anchor, start + 1) : anchor + 1;

		while (end < stops.Count - 1 && !Seam(end) && !TurnsAfter(end)) end++;

		end = Math.Min(end, stops.Count - 1);

		if (row?.Line.Destination is { } name && !string.IsNullOrWhiteSpace(name))
		{
			if (arrival) start = Named(name.Trim(), -1, start) ?? start;
			else end = Named(name.Trim(), 1, end) ?? end;
		}

		return end - start + 1 >= 2 ? (start, end) : null;

		string Id(int i) => stops[i].Station.Id;

		TimeSpan? Gap(int i) => (stops[i + 1].Scheduled ?? stops[i + 1].Realtime) - (stops[i].Scheduled ?? stops[i].Realtime);

		// The same stop twice in a row is a seam where the vehicle waits or comes back past stops it served before (12 at
		// Striesen), else two platforms of one stop on the way through (11 at Lennéplatz).
		bool Seam(int i) =>
			Id(i) == Id(i + 1) && (Gap(i) is not { } wait || wait >= Platforms || ComesBack(i))
			|| Gap(i) is { } gap && (gap < TimeSpan.FromMinutes(-2) || gap > rest);

		bool ComesBack(int i)
		{
			HashSet<string> before = [.. Enumerable.Range(Math.Max(0, i - Looking), Math.Min(i, Looking)).Select(Id)];

			return Enumerable.Range(i + 2, Math.Clamp(stops.Count - i - 2, 0, Looking)).Any(after => before.Contains(Id(after)));
		}

		// The way driven back, straight away (A, T, A) or after a loop (B, A, T, U, A, B): the loop belongs to both journeys.
		bool TurnsBefore(int i) =>
			Same(i - 1, i + 1) || Enumerable.Range(i + 2, MostLoop - 1).Any(back => Same(i - 1, back) && Same(i - 2, back + 1));

		bool TurnsAfter(int i) =>
			Same(i - 1, i + 1) || Enumerable.Range(i - MostLoop, MostLoop - 1).Any(there => Same(there, i + 1) && Same(there - 1, i + 2));

		bool Same(int a, int b) => a >= 0 && b < stops.Count && Id(a) == Id(b);

		// The stop with the name the row says ("Bühlau"), else one whose name holds it ("Bühlau Ullersdorfer Platz"):
		// the last such stop of the span found so far, or the first one beyond it.
		int? Named(string name, int step, int found)
		{
			int? holds = null;

			for (int i = anchor + step; i >= 0 && i < stops.Count; i += step)
			{
				if (Gap(Math.Min(i, i - step)) is { } gap && (gap < TimeSpan.FromMinutes(-2) || gap > Layover)) break;
				if (string.Equals(stops[i].Station.Name, name, StringComparison.OrdinalIgnoreCase)) return i;
				if (holds is { } known && ((found - i) * step < 0 || Id(known) == Id(i))) continue;
				if (Holds(stops[i].Station.Name, name)) holds = i;
			}

			return holds;
		}
	}

	/// <summary>The text holds the name as whole words.</summary>
	internal static bool Holds(string text, string name)
	{
		for (int i = text.IndexOf(name, StringComparison.OrdinalIgnoreCase); i >= 0; i = text.IndexOf(name, i + 1, StringComparison.OrdinalIgnoreCase))
		{
			int after = i + name.Length;

			if ((i == 0 || !char.IsLetterOrDigit(text[i - 1])) && (after == text.Length || !char.IsLetterOrDigit(text[after]))) return true;
		}

		return false;
	}

	/// <summary>
	/// The stops with the times of a later answer about the same run, which may hold only a part of it; a stop without news
	/// stays the same object. Null when that answer knows none of them.
	/// </summary>
	public static IReadOnlyList<RunStop>? WithTimes(IReadOnlyList<RunStop> stops, IReadOnlyList<RunStop> later)
	{
		Dictionary<(string, DateTimeOffset), RunStop> news = [];

		foreach (RunStop stop in later)
		{
			if (stop.Scheduled is { } plan) news[(stop.Station.Id, plan)] = stop;
		}

		bool known = false;

		RunStop Now(RunStop stop)
		{
			if (stop.Scheduled is not { } plan || !news.TryGetValue((stop.Station.Id, plan), out RunStop? now)) return stop;

			known = true;

			DateTimeOffset? real = now.Realtime ?? stop.Realtime;
			OccupancyLevel occupancy = now.Occupancy == OccupancyLevel.Unknown ? stop.Occupancy : now.Occupancy;

			return real == stop.Realtime && now.State == stop.State && occupancy == stop.Occupancy ? stop : new RunStop
			{
				Station = stop.Station,
				Position = stop.Position,
				Scheduled = plan,
				Realtime = real,
				State = now.State,
				Occupancy = occupancy
			};
		}

		List<RunStop> merged = [.. stops.Select(Now)];

		return known ? merged : null;
	}

	/// <summary>
	/// Index of the stop the vehicle has last reached (its real-time or scheduled time is not after
	/// <paramref name="now"/>); -1 when it has not reached the first stop yet.
	/// </summary>
	public static int VehicleIndex(IReadOnlyList<RunStop> stops, DateTimeOffset now)
	{
		int index = -1;

		for (int i = 0; i < stops.Count; i++)
		{
			if (stops[i].Effective is { } time && time <= now)
			{
				index = i;
			}
		}

		return index;
	}
}
