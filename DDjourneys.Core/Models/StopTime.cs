namespace DDjourneys.Core.Models;

/// <summary>
/// One stop of a leg, with its times.
/// </summary>
public sealed record StopTime
{
	/// <summary>Station where this event occurs.</summary>
	public required Station Station { get; init; }

	/// <summary>Scheduled arrival time. Null for the first stop of a leg.</summary>
	public DateTimeOffset? ScheduledArrival { get; init; }

	/// <summary>Realtime arrival time. Null when no realtime data exists.</summary>
	public DateTimeOffset? RealtimeArrival { get; init; }

	/// <summary>Scheduled departure time. Null for the final stop of a leg.</summary>
	public DateTimeOffset? ScheduledDeparture { get; init; }

	/// <summary>Realtime departure time. Null when no realtime data exists.</summary>
	public DateTimeOffset? RealtimeDeparture { get; init; }

	/// <summary>Platform or track information.</summary>
	public string? Platform { get; init; }

	/// <summary>Whether <see cref="Platform"/> is a platform (Steig) or a track (Gleis).</summary>
	public PlatformKind PlatformKind { get; init; }

	/// <summary>Whether this stop has been cancelled (arrival, departure or both).</summary>
	public bool IsCancelled { get; init; }

	/// <summary>
	/// The vehicle does not arrive here (nobody can get off). Providers that only know
	/// <see cref="IsCancelled"/> leave both directional flags false.
	/// </summary>
	public bool IsArrivalCancelled { get; init; }

	/// <summary>
	/// The vehicle does not depart from here (nobody can get on), e.g. a trip cut short at this stop.
	/// </summary>
	public bool IsDepartureCancelled { get; init; }

	/// <summary>Nobody can get on here.</summary>
	public bool CannotBoard =>
		IsDepartureCancelled || (IsCancelled && !IsArrivalCancelled && !IsDepartureCancelled);

	/// <summary>Nobody can get off here.</summary>
	public bool CannotAlight =>
		IsArrivalCancelled || (IsCancelled && !IsArrivalCancelled && !IsDepartureCancelled);

	/// <summary>Current occupancy level at this stop.</summary>
	public OccupancyLevel Occupancy { get; init; } = OccupancyLevel.Unknown;

	/// <summary>The provider's own object this stop was mapped from (diagnostics only).</summary>
	public object? ProviderData { get; init; }

	/// <summary>Effective arrival time using realtime data if available.</summary>
	public DateTimeOffset? EffectiveArrival => RealtimeArrival ?? ScheduledArrival;

	/// <summary>Effective departure time using realtime data if available.</summary>
	public DateTimeOffset? EffectiveDeparture => RealtimeDeparture ?? ScheduledDeparture;

	/// <summary>Null without real time.</summary>
	public TimeSpan? ArrivalDelay => RealtimeArrival - ScheduledArrival;

	/// <summary>Null without real time.</summary>
	public TimeSpan? DepartureDelay => RealtimeDeparture - ScheduledDeparture;
}
