using DDjourneys.Core.Models;

namespace DDjourneys.Core.Providers.Vvo.Models;

/// <summary>One entry of a PointFinder answer: "id|type|place|name|coordinate|coordinate|...".</summary>
public sealed class VvoPoint
{
	/// <summary>A stop number, or a prefixed id of another kind of place.</summary>
	public string Id { get; init; } = string.Empty;

	/// <summary>"stop", "POI", "coordinate", or empty.</summary>
	public string Type { get; init; } = string.Empty;

	/// <summary>City or locality.</summary>
	public string Place { get; init; } = string.Empty;

	public string? Name { get; init; }

	/// <summary>Usually the GK4 northing.</summary>
	public string? Coordinate1 { get; init; }

	/// <summary>Usually the GK4 easting.</summary>
	public string? Coordinate2 { get; init; }

	public bool IsStop => int.TryParse(Id, out _);

	/// <summary>
	/// The kind of point. The id says it first (numeric stop id, "streetID:", "poiID:", ...); the type
	/// column is the fallback.
	/// </summary>
	public PlaceKind Kind
	{
		get
		{
			if (IsStop) return PlaceKind.Stop;

			if (Id.StartsWith("streetID", StringComparison.OrdinalIgnoreCase)
				|| Id.StartsWith("addressID", StringComparison.OrdinalIgnoreCase)
				|| Id.StartsWith("buildingID", StringComparison.OrdinalIgnoreCase))
			{
				return PlaceKind.Address;
			}

			if (Id.StartsWith("poiID", StringComparison.OrdinalIgnoreCase)) return PlaceKind.Poi;

			if (Id.StartsWith("coord", StringComparison.OrdinalIgnoreCase)) return PlaceKind.Coordinate;

			if (Id.StartsWith("suburbID", StringComparison.OrdinalIgnoreCase)
				|| Id.StartsWith("placeID", StringComparison.OrdinalIgnoreCase))
			{
				return PlaceKind.Area;
			}

			return Type.ToUpperInvariant() switch
			{
				"POI" => PlaceKind.Poi,
				"ADDRESS" or "STREET" => PlaceKind.Address,
				"STOP" => PlaceKind.Stop,
				_ => PlaceKind.Area
			};
		}
	}

	public static VvoPoint Parse(string? raw)
	{
		string[] fields = (raw ?? string.Empty).Split('|');

		return new VvoPoint
		{
			Id = fields[0],
			Type = fields.ElementAtOrDefault(1) ?? string.Empty,
			Place = fields.ElementAtOrDefault(2) ?? string.Empty,
			Name = fields.ElementAtOrDefault(3),
			Coordinate1 = fields.ElementAtOrDefault(4),
			Coordinate2 = fields.ElementAtOrDefault(5)
		};
	}
}
