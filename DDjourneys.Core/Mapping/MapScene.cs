using System.Text.Json;
using DDjourneys.Core.Serialization;

namespace DDjourneys.Core.Mapping;

/// <summary>What a marker looks like on the map.</summary>
public enum MapMarkerKind
{
	/// <summary>A stop: small ring in the colour of its line.</summary>
	Stop,

	/// <summary>Where the journey starts.</summary>
	Start,

	/// <summary>Where the journey ends.</summary>
	End,

	/// <summary>A live vehicle: a pill carrying the line number.</summary>
	Vehicle,

	/// <summary>A vehicle where its times say it should be: the same pill, hollow.</summary>
	Estimated,

	/// <summary>The stop that is meant (selected stop, position of the vehicle on its run).</summary>
	Current,

	/// <summary>The passenger.</summary>
	Me,

	/// <summary>A service point or another place of interest.</summary>
	Poi,

	/// <summary>An intermediate stop: a small, quiet dot without a name; the popup tells it.</summary>
	Knot,

	/// <summary>A park &amp; ride site: a small square with a P, coloured by how full it is.</summary>
	Parking,

	/// <summary>A virtual bike station (an area without docks): a dashed disc with a bike and the count beside it.</summary>
	Bike,

	/// <summary>A physical bike station with docks (a MOBIpunkt): a solid rounded square with a bike and the count.</summary>
	Dock,

	/// <summary>A platform, track or pier of the chosen stop: a small sign with its number (the label).</summary>
	Platform,

	/// <summary>A shared vehicle standing free: a small disc in the operator's colour; the label is its glyph (b, e, c, s).</summary>
	Shared
}

/// <summary>One marker. <see cref="Id"/> is stable so a moving marker is updated, not recreated.</summary>
public sealed record MapMarker(string Id, double Latitude, double Longitude, string Label,
	MapMarkerKind Kind = MapMarkerKind.Stop, string? Color = null, string? Title = null,
	string? Subtitle = null);

/// <summary>A path on the map.</summary>
public sealed record MapLine(IReadOnlyList<(double Latitude, double Longitude)> Points, string Color,
	bool Dashed = false, int Weight = 5, double Opacity = 1);

/// <summary>A filled area on the map (a tariff zone): its closed rings, a fill colour and a label inside it.</summary>
public sealed record MapPolygon(IReadOnlyList<IReadOnlyList<(double Latitude, double Longitude)>> Rings,
	string Color, double Opacity = 0.12, string? Label = null, double? LabelLat = null, double? LabelLon = null);

/// <summary>The lines between filled areas, each drawn once: solid ones and quieter, dashed ones.</summary>
public sealed record MapBorders(IReadOnlyList<IReadOnlyList<(double Latitude, double Longitude)>> Solid,
	IReadOnlyList<IReadOnlyList<(double Latitude, double Longitude)>> Dashed, string Color);

/// <summary>
/// Everything one map shows. The map itself (MapLibre GL in a HybridWebView) is told about it as JSON; this type
/// knows nothing about the UI and is the only contract between the app and the map page.
/// </summary>
public sealed class MapScene
{
	public static MapScene Empty { get; } = new();

	public IReadOnlyList<MapMarker> Markers { get; init; } = [];

	public IReadOnlyList<MapLine> Lines { get; init; } = [];

	/// <summary>Filled areas (tariff zones); drawn under the lines of the same payload.</summary>
	public IReadOnlyList<MapPolygon> Polygons { get; init; } = [];

	/// <summary>The borders of <see cref="Polygons"/>.</summary>
	public MapBorders? Borders { get; init; }

	/// <summary>Zoom to everything after applying; false keeps the view the user has chosen.</summary>
	public bool Fit { get; init; } = true;

	/// <summary>For a layer: the map zoom from which its markers are shown (dense layers stay off the city view).</summary>
	public double? MinZoom { get; init; }

	public bool IsEmpty => Markers.Count == 0 && Lines.Count == 0 && Polygons.Count == 0;

	private static string KindName(MapMarkerKind kind) =>
		kind switch
		{
			MapMarkerKind.Start => "start",
			MapMarkerKind.End => "end",
			MapMarkerKind.Vehicle => "vehicle",
			MapMarkerKind.Estimated => "estimate",
			MapMarkerKind.Current => "current",
			MapMarkerKind.Me => "me",
			MapMarkerKind.Poi => "poi",
			MapMarkerKind.Knot => "knot",
			MapMarkerKind.Parking => "parking",
			MapMarkerKind.Bike => "bike",
			MapMarkerKind.Dock => "dock",
			MapMarkerKind.Platform => "platform",
			MapMarkerKind.Shared => "shared",
			_ => "stop"
		};

	/// <summary>
	/// The longitude halfway between the outermost markers. The names of start and end stand towards it: beside a marker
	/// at the right edge of the map there is no room for one.
	/// </summary>
	private double Middle()
	{
		double west = double.PositiveInfinity;
		double east = double.NegativeInfinity;

		foreach (MapMarker marker in Markers)
		{
			if (marker.Kind == MapMarkerKind.Me || !IsValid(marker.Latitude, marker.Longitude)) continue;

			west = Math.Min(west, marker.Longitude);
			east = Math.Max(east, marker.Longitude);
		}

		return east > west ? (west + east) / 2 : double.PositiveInfinity;
	}

	private static bool IsValid(double latitude, double longitude) =>
		double.IsFinite(latitude)
		&& double.IsFinite(longitude)
		&& latitude is >= -90 and <= 90
		&& longitude is >= -180 and <= 180
		&& !(latitude == 0 && longitude == 0);

	/// <summary>
	/// The scene as the JSON the map page expects (<c>ddMap.set(...)</c>). Invalid coordinates are dropped.
	/// <paramref name="color"/> turns a stored colour into the one to draw (the app stores theme references, resolved
	/// at send time, so a scene follows theme changes); <paramref name="fit"/> overrides <see cref="Fit"/> (a re-send
	/// after a theme change must not move the view). <paramref name="lines"/> false leaves the lines out: the map keeps
	/// the ones it has (a moving vehicle sends its scene every two seconds, the way under it stays the same).
	/// </summary>
	public string ToJson(bool dark, Func<string, string>? color = null, bool? fit = null, bool lines = true) => Wire.Text(writer =>
	{
		writer.WriteStartObject();
		writer.WriteBoolean("dark", dark);
		writer.WriteBoolean("fit", fit ?? Fit);

		if (MinZoom is { } minZoom)
		{
			writer.WriteNumber("minZoom", minZoom);
		}

		writer.WriteStartArray("markers");

		double middle = Middle();

		foreach (MapMarker marker in Markers.Where(marker => IsValid(marker.Latitude, marker.Longitude)))
		{
			writer.WriteStartObject();
			writer.WriteString("id", marker.Id);
			writer.WriteNumber("lat", marker.Latitude);
			writer.WriteNumber("lon", marker.Longitude);
			writer.WriteString("label", marker.Label);
			writer.WriteString("kind", KindName(marker.Kind));

			if (marker.Kind is MapMarkerKind.Start or MapMarkerKind.End && marker.Longitude > middle) writer.WriteBoolean("left", true);

			if (marker.Color is not null)
			{
				writer.WriteString("color", color is null ? marker.Color : color(marker.Color));
			}

			if (marker.Title is not null)
			{
				writer.WriteString("title", marker.Title);
			}

			if (marker.Subtitle is not null)
			{
				writer.WriteString("subtitle", marker.Subtitle);
			}

			writer.WriteEndObject();
		}

		writer.WriteEndArray();

		if (lines) WriteLines(writer, color);

		// The same payload serves scenes ("set") and layers ("layer"): polygons ride along with the lines.
		writer.WriteStartArray("polygons");

		foreach (MapPolygon polygon in Polygons)
		{
			writer.WriteStartObject();
			writer.WriteString("color", color is null ? polygon.Color : color(polygon.Color));
			writer.WriteNumber("opacity", Math.Clamp(polygon.Opacity, 0.02, 0.5));

			if (polygon.Label is { Length: > 0 } label)
			{
				writer.WriteString("label", label);

				if (polygon.LabelLat is { } labelLat
					&& polygon.LabelLon is { } labelLon
					&& IsValid(labelLat, labelLon))
				{
					writer.WriteStartArray("at");
					writer.WriteNumberValue(labelLat);
					writer.WriteNumberValue(labelLon);
					writer.WriteEndArray();
				}
			}

			WritePaths(writer, "rings", polygon.Rings);
			writer.WriteEndObject();
		}

		writer.WriteEndArray();

		if (Borders is { } borders)
		{
			writer.WriteStartObject("borders");
			writer.WriteString("color", color is null ? borders.Color : color(borders.Color));
			WritePaths(writer, "solid", borders.Solid);
			WritePaths(writer, "dashed", borders.Dashed);
			writer.WriteEndObject();
		}

		writer.WriteEndObject();
	});

	/// <summary>
	/// Paths as flat rows of whole 1/100000 degrees (about a metre): the first point, then every point's distance from
	/// the one before. Thousands of zone points are a third as long as written out.
	/// </summary>
	private static void WritePaths(Utf8JsonWriter writer, string name,
		IReadOnlyList<IReadOnlyList<(double Latitude, double Longitude)>> paths)
	{
		writer.WriteStartArray(name);

		foreach (IReadOnlyList<(double Latitude, double Longitude)> path in paths)
		{
			(int Latitude, int Longitude) last = default;

			writer.WriteStartArray();

			foreach ((double latitude, double longitude) in path)
			{
				(int Latitude, int Longitude) point = ((int)Math.Round(latitude * 1e5), (int)Math.Round(longitude * 1e5));

				writer.WriteNumberValue(point.Latitude - last.Latitude);
				writer.WriteNumberValue(point.Longitude - last.Longitude);
				last = point;
			}

			writer.WriteEndArray();
		}

		writer.WriteEndArray();
	}

	/// <summary>The paths, points that are none dropped.</summary>
	private void WriteLines(Utf8JsonWriter writer, Func<string, string>? color)
	{
		writer.WriteStartArray("lines");

		foreach (MapLine line in Lines)
		{
			var points = line.Points.Where(point => IsValid(point.Latitude, point.Longitude)).ToArray();

			if (points.Length < 2) continue;

			writer.WriteStartObject();
			writer.WriteString("color", color is null ? line.Color : color(line.Color));
			writer.WriteBoolean("dashed", line.Dashed);
			writer.WriteNumber("weight", line.Weight);
			writer.WriteNumber("opacity", Math.Clamp(line.Opacity, 0.05, 1));
			writer.WriteStartArray("points");

			foreach ((double latitude, double longitude) in points)
			{
				writer.WriteStartArray();
				writer.WriteNumberValue(latitude);
				writer.WriteNumberValue(longitude);
				writer.WriteEndArray();
			}

			writer.WriteEndArray();
			writer.WriteEndObject();
		}

		writer.WriteEndArray();
	}
}
