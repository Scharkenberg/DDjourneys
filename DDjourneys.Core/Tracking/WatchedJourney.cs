namespace DDjourneys.Core.Tracking;

public enum WatchStatus
{
	Planned,
	Active,
	Recent,
	Deactivated
}

/// <summary>
/// Which alerts a followed journey raises, and on which days it repeats (<see cref="Weekdays"/>: null or
/// empty = followed once).
/// </summary>
public sealed record WatchOptions(
	bool StartAlert = true,
	int StartLeadMinutes = 5,
	bool ChangeAlert = true,
	bool ProblemAlert = true,
	IReadOnlyList<DayOfWeek>? Weekdays = null)
{
	/// <summary>The service's limit of repeating journeys per account (reference client).</summary>
	public const int MaxRepeating = 5;

	/// <summary>
	/// The days a journey of this day may repeat on, as the reference client offers them: a journey on a
	/// working day on any of Monday to Friday, one on a Saturday or Sunday on that day only (the timetable
	/// of the other days is another one).
	/// </summary>
	public static IReadOnlyList<DayOfWeek> RepeatChoices(DayOfWeek journeyDay) =>
		journeyDay is DayOfWeek.Saturday or DayOfWeek.Sunday
			? [journeyDay]
			: [DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday];

	/// <summary>Equal by content: the days are compared as a sequence (a list is a new one after every answer).</summary>
	public bool Equals(WatchOptions? other) =>
		other is not null
		&& StartAlert == other.StartAlert
		&& StartLeadMinutes == other.StartLeadMinutes
		&& ChangeAlert == other.ChangeAlert
		&& ProblemAlert == other.ProblemAlert
		&& (Weekdays ?? []).SequenceEqual(other.Weekdays ?? []);

	public override int GetHashCode() =>
		HashCode.Combine(StartAlert, StartLeadMinutes, ChangeAlert, ProblemAlert, Weekdays?.Count ?? 0);

	/// <summary>The same options with one day switched; the days stay in the order of the week from Monday.</summary>
	public WatchOptions Toggle(DayOfWeek day)
	{
		List<DayOfWeek> days = [.. Weekdays ?? []];

		if (!days.Remove(day))
		{
			days.Add(day);
		}

		days.Sort((a, b) => (((int)a + 6) % 7).CompareTo(((int)b + 6) % 7));

		return this with { Weekdays = days.Count > 0 ? days : null };
	}

	public static WatchOptions Default { get; } = new();

	/// <summary>The lead times the reference client offers (minutes).</summary>
	public static IReadOnlyList<int> LeadChoices { get; } = [3, 5, 10, 15, 20, 30, 45, 60];
}

/// <summary>One followed journey as shown on the overview page. Display values only.</summary>
public sealed record WatchedJourney(
	string PlanId,
	string? JourneyKey,
	string Origin,
	string Destination,
	DateTimeOffset? Departure,
	DateTimeOffset? Arrival,
	IReadOnlyList<string> Lines,
	WatchStatus Status,
	TrackingPhase Phase,
	double Progress,
	string? CurrentLine,
	string? NextStop,
	DateTimeOffset? NextStopTime,
	string? LatestNotice,
	WatchOptions Options,
	bool IsPeriodic,
	IReadOnlyList<bool>? EnsuredChanges = null,
	IReadOnlyList<WatchedNotice>? Notices = null);

/// <summary>One message of a followed journey. The reference client lists all of them, newest first.</summary>
public sealed record WatchedNotice(
	DateTimeOffset? Time,
	string Text,
	bool IsProblem);
