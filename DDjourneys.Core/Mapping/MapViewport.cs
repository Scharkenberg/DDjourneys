using DDjourneys.Core.Models;

namespace DDjourneys.Core.Mapping;

/// <summary>The area a map currently shows, as the map page reports it after every pan or zoom.</summary>
public sealed record MapViewport(double South, double West, double North, double East, double Zoom,
	double Latitude, double Longitude)
{
	/// <summary>Distance from the centre to the farthest corner, capped (the VVO answers boxes up to 10 km, TRIAS less).</summary>
	public int RadiusMeters(int maximum = 10_000) =>
		(int)Math.Clamp(
			Math.Max(GeoMath.DistanceMeters(Latitude, Longitude, North, East),
				GeoMath.DistanceMeters(Latitude, Longitude, South, West)),
			100,
			maximum);

	/// <summary>The view with more around it.</summary>
	public MapViewport Widened(double factor)
	{
		double height = (North - South) * (factor - 1) / 2, width = (East - West) * (factor - 1) / 2;

		return this with { South = South - height, North = North + height, West = West - width, East = East + width };
	}

	/// <summary>How many metres one unit of a map this wide shows (its zoom levels differ from engine to engine).</summary>
	public double MetersPerUnit(double width) => GeoMath.DistanceMeters(Latitude, West, Latitude, East) / width;
}
