using System.Globalization;

namespace DDjourneys.Core.Models;

/// <summary>Where a position came from.</summary>
public enum VehicleSource
{
	Unknown,

	/// <summary>A radio telegram of the vehicle (R09).</summary>
	Telegram,
	Gps,

	/// <summary>No position of the vehicle: where its times say it should be.</summary>
	Estimated
}

/// <summary>One live position of a vehicle.</summary>
public sealed class LiveVehicle
{
	/// <summary>Line number as the transport company numbers it internally; 0 for a line without one ("S1").</summary>
	public int Line { get; init; }

	/// <summary>The line as passengers know it.</summary>
	public string Name { get => field ?? Line.ToString(CultureInfo.InvariantCulture); init; }

	/// <summary>Where it goes, when known.</summary>
	public string? Direction { get; init; }

	/// <summary>The stop it comes to next, when known.</summary>
	public string? NextStop { get; init; }

	/// <summary>The run, when it is known (its stops can be asked for).</summary>
	public Departure? Departure { get; init; }

	/// <summary>Identifies one vehicle run of the line.</summary>
	public int Run { get; init; }

	public double Latitude { get; init; }

	public double Longitude { get; init; }

	public DateTimeOffset Time { get; init; }

	/// <summary>Positive: late. Null when the source does not say.</summary>
	public TimeSpan? Delay { get; init; }

	public VehicleSource Source { get; init; }

	public int Region { get; init; }

	public string Key { get => field ?? FormattableString.Invariant($"{Region}:{Line}:{Run}"); init; }

	public bool IsEstimated => Source == VehicleSource.Estimated;
}

/// <summary>What the passenger wants to see.</summary>
public sealed class VehicleFilter
{
	/// <summary>Empty: all lines.</summary>
	public IReadOnlyList<int> Lines { get; init; } = [];

	/// <summary>0 is Dresden.</summary>
	public int Region { get; init; }
}
