namespace DDjourneys.Core.Tracking.Live;

/// <summary>The get-off alarm of a followed ride (roadmap #9): how long before the alighting stop it rings.</summary>
public static class GetOffAlarm
{
	/// <summary>The lead times the app offers, minutes; 0 means the alarm is off.</summary>
	public static IReadOnlyList<int> LeadChoices { get; } = [0, 1, 2, 3];

	/// <summary>The stored lead brought back into the offered range (a preference can hold anything).</summary>
	public static int Lead(int minutes) =>
		Math.Clamp(minutes, LeadChoices[0], LeadChoices[^1]);

	/// <summary>The alarm's own default (what the notification alone did before the alarm existed: about a minute).</summary>
	public const int DefaultLead = 1;

	/// <summary>
	/// Whether the alarm is due at <paramref name="now"/>: the ride ends within the lead time (or has just
	/// passed it - a late alert still tells the passenger to get off). Once per ride, whatever calls this.
	/// </summary>
	public static bool Due(DateTimeOffset? alightingAt, int leadMinutes, DateTimeOffset now)
	{
		if (leadMinutes <= 0 || alightingAt is not { } at)
		{
			return false;
		}

		return at - now <= TimeSpan.FromMinutes(Lead(leadMinutes));
	}
}
