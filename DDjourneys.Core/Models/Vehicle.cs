namespace DDjourneys.Core.Models;

/// <summary>Represents the occupancy level of a vehicle or stop.</summary>
public enum OccupancyLevel
{
	/// <summary>Occupancy information is not available.</summary>
	Unknown = 0,

	/// <summary>Very few passengers, plenty of space.</summary>
	VeryLow,

	/// <summary>Few passengers, good space available.</summary>
	Low,

	/// <summary>Moderate number of passengers.</summary>
	Medium,

	/// <summary>Many passengers, limited space.</summary>
	High,

	/// <summary>Vehicle is full or nearly full.</summary>
	Full,

	/// <summary>Vehicle is overloaded, standing room only or no space.</summary>
	Overloaded
}

/// <summary>
/// A physical vehicle or the run it is on, as far as the provider names it.
/// </summary>
public sealed class Vehicle
{
	/// <summary>Provider-specific vehicle identifier.</summary>
	public string? Id { get; init; }

	/// <summary>Human-readable vehicle name or number.</summary>
	public string? Name { get; init; }

	/// <summary>Operator owning or operating the vehicle.</summary>
	public string? Operator { get; init; }

	/// <summary>Operator code identifier.</summary>
	public string? OperatorCode { get; init; }

	/// <summary>Product name or category.</summary>
	public string? ProductName { get; init; }

	/// <summary>VVO data link identifier.</summary>
	public string? DlId { get; init; }

	/// <summary>Provider-independent identifier.</summary>
	public string? StatelessId { get; init; }

	/// <summary>Current occupancy level of the vehicle.</summary>
	public OccupancyLevel Occupancy { get; init; } = OccupancyLevel.Unknown;

	/// <summary>Optional vehicle accessibility information.</summary>
	public AccessibilityInfo? Accessibility { get; init; }
}

/// <summary>Accessibility properties of a vehicle.</summary>
public sealed class AccessibilityInfo
{
	/// <summary>Whether wheelchair access is available.</summary>
	public bool? WheelchairAccessible { get; init; }

	/// <summary>Whether bicycle transport is available.</summary>
	public bool? BicycleAccessible { get; init; }

	/// <summary>Whether the vehicle has low-floor access.</summary>
	public bool? LowFloor { get; init; }
}

/// <summary>A WGS84 position.</summary>
public sealed class GeoPosition
{
	public double Latitude { get; init; }

	public double Longitude { get; init; }
}
