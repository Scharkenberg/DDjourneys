namespace DDjourneys.Core.Models;

/// <summary>Describes a request to find journeys between two locations.</summary>
public sealed record JourneyQuery
{
	/// <summary>Starting station or location.</summary>
	public required Location From { get; init; }

	/// <summary>Destination station or location.</summary>
	public required Location To { get; init; }

	/// <summary>The places on the way, in order, each with how long to stay there.</summary>
	public IReadOnlyList<Stopover> Stopovers { get; init; } = [];

	/// <summary>
	/// The only stopover: all a provider can be asked for. With several the sections are searched one by one
	/// (see <see cref="Services.ViaRouting"/>) and no provider sees a query that has them.
	/// </summary>
	public Location? Via => Stopovers.Count == 1 ? Stopovers[0].Place : null;

	/// <summary>
	/// Requested date and time.
	///
	/// Interpretation depends on SearchMode.
	/// </summary>
	public DateTimeOffset DateTime { get; init; } = DateTimeOffset.Now;

	/// <summary>The time was "now": the same search asked again later asks from then on.</summary>
	public bool IsNow { get; init; }

	/// <summary>Whether DateTime represents departure or arrival.</summary>
	public JourneySearchMode SearchMode { get; init; } = JourneySearchMode.Departure;

	/// <summary>
	/// Maximum number of journeys requested.
	///
	/// Used as a hint for providers that support limiting results.
	/// </summary>
	public int MaxResults { get; init; } = 5;

	/// <summary>Maximum duration of a provider request, in seconds.</summary>
	public int TimeoutSeconds { get; init; } = 15;

	/// <summary>Routing wishes (transfers, walking pace, modes, accessibility).</summary>
	public RoutingPreferences Routing { get; init; } = RoutingPreferences.Default;
}

/// <summary>A place on the way (stop, address, point of interest) and the minutes to stay there; one minute is "no matter".</summary>
public sealed record Stopover(Location Place, int Minutes = 1)
{
	/// <summary>More of them cost one more search each and fit no phone screen.</summary>
	public const int Most = 4;
}

/// <summary>
/// A stopover of a journey that was put together from separate searches: between the legs <paramref name="AfterLeg"/>
/// and the next one, or null when the passenger simply stays in the vehicle that passes it.
/// </summary>
public sealed record JourneyStay(Stopover Stop, int? AfterLeg);

/// <summary>Defines how the requested time is interpreted.</summary>
public enum JourneySearchMode
{
	/// <summary>Find journeys leaving after the requested time.</summary>
	Departure = 0,

	/// <summary>Find journeys arriving before the requested time.</summary>
	Arrival = 1
}
