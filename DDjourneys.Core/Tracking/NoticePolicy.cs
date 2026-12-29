namespace DDjourneys.Core.Tracking;

public enum NoticeKind
{
	Information,
	ConnectionRisk,
	Cancellation,

	/// <summary>
	/// "Einstieg X: bitte gehen Sie zur Haltestelle X Steig 1": of use until the ride begins; the service never
	/// withdraws it, so it ages out here.
	/// </summary>
	Instruction
}

/// <summary>
/// How long the newest notice of a followed journey stays on screen (a newer one replaces it anyway).
/// </summary>
public static class NoticePolicy
{
	/// <summary>General information (diversions, works) stays relevant for a ride's length.</summary>
	public static TimeSpan InformationAge { get; } = TimeSpan.FromMinutes(30);

	/// <summary>A boarding instruction is about the next minutes, not the ride.</summary>
	public static TimeSpan InstructionAge { get; } = TimeSpan.FromMinutes(15);

	/// <summary>True for the wording of a boarding instruction (German; the service sends German only).</summary>
	public static bool IsBoardingInstruction(string? text) =>
		!string.IsNullOrWhiteSpace(text)
		&& (text.Contains("Einstieg", StringComparison.OrdinalIgnoreCase)
			|| text.Contains("gehen Sie zur Haltestelle", StringComparison.OrdinalIgnoreCase)
			|| text.Contains("gehen Sie zum", StringComparison.OrdinalIgnoreCase)
			|| text.Contains("go to the stop", StringComparison.OrdinalIgnoreCase));

	/// <summary>A connection warning is only valid while the connection is still at risk; without a live risk it fades fast.</summary>
	public static TimeSpan RiskAge { get; } = TimeSpan.FromMinutes(10);

	/// <param name="time">When the notice was issued; null if unknown (then it never ages out).</param>
	/// <param name="journeyOver">Arrived, or no longer followed.</param>
	/// <param name="liveRisk">The real-time check currently finds an unreachable change.</param>
	public static bool IsCurrent(NoticeKind kind, DateTimeOffset? time, bool journeyOver, bool liveRisk, DateTimeOffset now)
	{
		if (journeyOver) return false;

		TimeSpan? age =
			kind switch
			{
				NoticeKind.Cancellation => null,
				NoticeKind.ConnectionRisk => liveRisk ? null : RiskAge,
				NoticeKind.Instruction => InstructionAge,
				_ => InformationAge
			};

		return !(now > time + age);
	}
}
