using System.Globalization;
using ProjNet.CoordinateSystems;
using ProjNet.CoordinateSystems.Transformations;

namespace DDjourneys.Core.Providers.Vvo.Mapping;

/// <summary>
/// Converts the Gauss-Krueger zone 4 coordinates (DHDN, EPSG:31468) of the VVO WebAPI to WGS84.
/// One place for every VVO coordinate: trip stops, map paths and PointFinder results.
/// </summary>
public static class VvoCoordinateConverter
{
	// GK4 easting is the zone's false easting (4 500 000) plus/minus the distance from the 12th meridian
	// (about 4.2 to 4.8 million in Saxony); the northing is the distance from the equator (about 5.5 to
	// 5.7 million in Saxony). The ranges are wide: they reject "0", empty and cut-off values.
	private const double MinEasting = 3_000_000;
	private const double MaxEasting = 5_000_000;
	private const double MinNorthing = 5_000_000;
	private const double MaxNorthing = 7_000_000;

	private static readonly Lazy<ICoordinateTransformation> Gk4ToWgs84 = new(CreateGk4ToWgs84Transformation);

	private static readonly Lazy<MathTransform> Wgs84ToGk4 =
		new(() => Gk4ToWgs84.Value.MathTransform.Inverse());

	/// <summary>Converts a GK4 point; <paramref name="easting"/> is the "Rechtswert", <paramref name="northing"/> the "Hochwert".</summary>
	public static (double Latitude, double Longitude) FromGk4(double easting, double northing)
	{
		(double longitude, double latitude) = Gk4ToWgs84.Value.MathTransform.Transform(easting, northing);

		return (latitude, longitude);
	}

	/// <summary>Converts a WGS84 point to GK4 (the form the PointFinder coordinate query takes).</summary>
	/// <returns>False when the point is not finite or lies outside zone 4 (the result would be meaningless).</returns>
	public static bool TryToGk4(double latitude, double longitude,
		out (double Easting, double Northing) result)
	{
		result = default;

		if (!double.IsFinite(latitude)
			|| !double.IsFinite(longitude)
			|| latitude is < 46 or > 56
			|| longitude is < 9 or > 15)
		{
			return false;
		}

		(double easting, double northing) = Wgs84ToGk4.Value.Transform(longitude, latitude);

		result = (easting, northing);

		return IsInRange(easting, northing);
	}

	/// <summary>
	/// Converts a coordinate pair of the API, which names the northing like a latitude and the easting like a
	/// longitude; the two are told apart by their size, so a swapped pair is no other place.
	/// </summary>
	/// <returns>False when the pair is no plausible GK4 point ("0", cut off).</returns>
	public static bool TryFromPair(double first, double second, out (double Latitude, double Longitude) result)
	{
		(double northing, double easting) = first >= MinNorthing ? (first, second) : (second, first);

		bool plausible = IsInRange(easting, northing);

		result = plausible ? FromGk4(easting, northing) : default;

		return plausible;
	}

	/// <summary>Same, for the text fields of a PointFinder entry.</summary>
	public static bool TryFromPointFields(string? first, string? second, out (double Latitude, double Longitude) result)
	{
		result = default;

		return double.TryParse(first, NumberStyles.Float, CultureInfo.InvariantCulture, out double a)
			&& double.TryParse(second, NumberStyles.Float, CultureInfo.InvariantCulture, out double b)
			&& TryFromPair(a, b, out result);
	}

	private static bool IsInRange(double easting, double northing) =>
		easting is >= MinEasting and < MaxEasting && northing is >= MinNorthing and < MaxNorthing;

	private static ICoordinateTransformation CreateGk4ToWgs84Transformation()
	{
		const string gk4Wkt =
			"""
			PROJCS["DHDN / 3-degree Gauss-Kruger zone 4",
				GEOGCS["DHDN",
					DATUM["Deutsches_Hauptdreiecksnetz",
						SPHEROID["Bessel 1841",6377397.155,299.1528128],
						TOWGS84[598.1,73.7,418.2,0.202,0.045,-2.455,6.7]],
					PRIMEM["Greenwich",0],
					UNIT["degree",0.0174532925199433]],
				PROJECTION["Transverse_Mercator"],
				PARAMETER["latitude_of_origin",0],
				PARAMETER["central_meridian",12],
				PARAMETER["scale_factor",1],
				PARAMETER["false_easting",4500000],
				PARAMETER["false_northing",0],
				UNIT["metre",1]]
			""";

		return new CoordinateTransformationFactory().CreateFromCoordinateSystems(
			new CoordinateSystemFactory().CreateFromWkt(gk4Wkt), GeographicCoordinateSystem.WGS84);
	}
}
