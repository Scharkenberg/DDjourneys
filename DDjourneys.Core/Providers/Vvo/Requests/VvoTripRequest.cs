using System.Text.Json.Serialization;

namespace DDjourneys.Core.Providers.Vvo.Requests;

/// <summary>Trip planning (POST tr/trips).</summary>
public class VvoTripRequest
{
	/// <summary>Origin stop or location ID.</summary>
	[JsonPropertyName("origin")]
	public required string Origin { get; init; }

	/// <summary>Destination stop or location ID.</summary>
	[JsonPropertyName("destination")]
	public required string Destination { get; init; }

	[JsonPropertyName("time")]
	public DateTimeOffset Time { get; init; }

	/// <summary>true: arrive before the time; false: depart after it.</summary>
	[JsonPropertyName("isarrivaltime")]
	public bool IsArrivalTime { get; init; }

	/// <summary>Include current short-term route changes and disruption data.</summary>
	[JsonPropertyName("shorttermchanges")]
	public bool ShortTermChanges { get; init; } = true;

	/// <summary>Intermediate stop the journey has to pass through (stop id); omitted when there is none.</summary>
	[JsonPropertyName("via")]
	public string? Via { get; init; }

	[JsonPropertyName("standardSettings")]
	public VvoStandardSettings StandardSettings { get; init; } = new();

	[JsonPropertyName("mobilitySettings")]
	public VvoMobilitySettings MobilitySettings { get; init; } = new();
}

/// <summary>General VVO journey preferences.</summary>
public sealed class VvoStandardSettings
{
	/// <summary>Unlimited, Two, One, None.</summary>
	[JsonPropertyName("maxChanges")]
	public string MaxChanges { get; init; } = "Unlimited";

	/// <summary>VerySlow, Slow, Normal, Fast, VeryFast.</summary>
	[JsonPropertyName("walkingSpeed")]
	public string WalkingSpeed { get; init; } = "Normal";

	/// <summary>Maximum walking time to an alternative stop, in minutes.</summary>
	[JsonPropertyName("footpathToStop")]
	public int FootpathToStop { get; init; } = 5;

	[JsonPropertyName("includeAlternativeStops")]
	public bool IncludeAlternativeStops { get; init; } = true;

	/// <summary>None, LocalTraffic, or empty for no restriction.</summary>
	[JsonPropertyName("extraCharge")]
	public string ExtraCharge { get; init; } = string.Empty;

	/// <summary>Allowed VVO modes of transport.</summary>
	[JsonPropertyName("mot")]
	public IReadOnlyList<string> ModesOfTransport { get; init; } =
	[
		"Tram",
		"CityBus",
		"IntercityBus",
		"SuburbanRailway",
		"Train",
		"Cableway",
		"Ferry",
		"HailedSharedTaxi"
	];
}

/// <summary>VVO accessibility-related journey preferences.</summary>
public sealed class VvoMobilitySettings
{
	/// <summary>None, Medium, High, Individual; the switches below count only with Individual.</summary>
	[JsonPropertyName("mobilityRestriction")]
	public string MobilityRestriction { get; init; } = "None";

	[JsonPropertyName("solidStairs")]
	public bool SolidStairs { get; init; } = true;

	[JsonPropertyName("escalators")]
	public bool Escalators { get; init; } = true;

	[JsonPropertyName("leastChange")]
	public bool LeastChange { get; init; }

	/// <summary>Any, SmallStep, NoStep.</summary>
	[JsonPropertyName("entrance")]
	public string Entrance { get; init; } = "Any";
}
