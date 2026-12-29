using DDjourneys.Core.Models;
using DDjourneys.Core.Providers.Vvo.Models;

namespace DDjourneys.Core.Providers.Vvo.Mapping;

/// <summary>Transport mode and occupancy vocabulary of VVO.</summary>
public static class VvoModeMapper
{
	public static TransitMode MapMode(VvoMot? mot) =>
		mot is null ? TransitMode.Unknown : MapMode(mot.Type, mot.Name);

	/// <summary>The name counts beside the type only where <paramref name="name"/> is given.</summary>
	public static TransitMode MapMode(string? type, string? name)
	{
		if (string.Equals(type, "Footpath", StringComparison.OrdinalIgnoreCase)) return TransitMode.Walk;

		// An on-demand run (Anruf-Linien-Bus, the DVB brand alita): the VVO marks it by its mot type,
		// the same marker the other apps of the region read. A taxi said by the line name alone stays a taxi.
		if (string.Equals(type, "Alita", StringComparison.OrdinalIgnoreCase)
			|| string.Equals(type, "HailedSharedTaxi", StringComparison.OrdinalIgnoreCase))
		{
			return TransitMode.OnDemand;
		}

		string value = $"{type} {name}".ToLowerInvariant();

		if (value.Contains("tram")) return TransitMode.Tram;

		if (value.Contains("bus")) return TransitMode.Bus;

		if (value.Contains("s-bahn")
			|| value.Contains("suburban")
			|| string.Equals(type, "RapidTransit", StringComparison.OrdinalIgnoreCase))
		{
			return TransitMode.SuburbanRail;
		}

		if (string.Equals(type, "Train", StringComparison.OrdinalIgnoreCase))
		{
			// The VVO calls every train a train: an IC is told by its name.
			return ModeGuess.IsLongDistance(name) ? TransitMode.LongDistanceTrain : TransitMode.RegionalTrain;
		}

		if (value.Contains("ferry")) return TransitMode.Ferry;

		if (value.Contains("cableway") || value.Contains("cablecar") || value.Contains("cable car"))
		{
			return TransitMode.CableCar;
		}

		if (value.Contains("taxi")) return TransitMode.Taxi;

		return TransitMode.Unknown;
	}

	/// <summary>The modes as the API names them.</summary>
	public static IReadOnlyList<string> Names(ModeFilter modes) =>
		[.. Enum.GetValues<ModeFilter>()
			.Where(mode => mode is not ModeFilter.None and not ModeFilter.All && modes.HasFlag(mode))
			.Select(mode => mode.ToString())];

	public static OccupancyLevel MapOccupancy(string? occupancy)
	{
		if (string.IsNullOrWhiteSpace(occupancy)) return OccupancyLevel.Unknown;

		return occupancy.Trim().ToLowerInvariant() switch
		{
			"verylow" or "manyseats" => OccupancyLevel.VeryLow,
			"low" or "fewseats" => OccupancyLevel.Low,
			"medium" => OccupancyLevel.Medium,
			"high" or "standingonly" => OccupancyLevel.High,
			"full" => OccupancyLevel.Full,
			"veryhigh" or "overloaded" => OccupancyLevel.Overloaded,
			_ => OccupancyLevel.Unknown
		};
	}
}
