using System.Text.Json.Nodes;

namespace DDjourneys.Core.Mapping;

/// <summary>
/// The city map kept on the device: OpenFreeMap's vector tiles of a fixed box around Dresden and the style that
/// draws them, its files under one made-up address (<see cref="Address"/>) that each map engine reads from the
/// device in its own way. The download and the files are the app's (<c>CityTilesStore</c>).
/// </summary>
public static class CityTiles
{
	/// <summary>In front of every file the kept style names. The web page asks the app for them; the native map puts the folder here.</summary>
	public const string Address = "ddcity://city/";

	// The box: Radebeul and Weixdorf to Heidenau, Cossebaude to Schönfeld and the Pirna road.
	private const double South = 50.97;
	private const double North = 51.18;
	private const double West = 13.57;
	private const double East = 13.97;

	/// <summary>Shallowest level: the country around, on a handful of tiles.</summary>
	public const int MinZoom = 5;

	/// <summary>Deepest level there is; the engines draw closer views from it.</summary>
	public const int MaxZoom = 14;

	/// <summary>Average weight of a tile once unpacked, for the estimate shown before the download (33 tiles measured, December 2026).</summary>
	private const long BytesPerTile = 50 * 1024;

	// The letters kept of every font: Latin with its extensions (German, Czech, Sorbian, Polish) and punctuation.
	private static readonly int[] _letters = [0, 256, 512, 7680, 8192];

	/// <summary>Every tile of the box, shallowest level first: the overview arrives before the detail.</summary>
	public static IEnumerable<(int Zoom, int X, int Y)> Tiles()
	{
		for (int zoom = MinZoom; zoom <= MaxZoom; zoom++)
		{
			(int left, int top) = TileOf(North, West, zoom);
			(int right, int bottom) = TileOf(South, East, zoom);

			for (int y = top; y <= bottom; y++)
			{
				for (int x = left; x <= right; x++)
				{
					yield return (zoom, x, y);
				}
			}
		}
	}

	/// <summary>About how much the whole map weighs on the device.</summary>
	public static long EstimateBytes() => Tiles().Count() * BytesPerTile;

	/// <summary>Where the style says what its tiles are (TileJSON); null for a style without vector tiles.</summary>
	public static string? SourceAddress(JsonObject style) => VectorSource(style)?.Source["url"]?.GetValue<string>();

	/// <summary>
	/// The style as it is kept: every address under <see cref="Address"/>, only the vector tiles as a source, names in
	/// Latin letters only (no others are kept), and the files to load for it. Null when the service changed beyond recognition.
	/// </summary>
	public static CityStyle? Keep(JsonObject style, JsonObject tileJson)
	{
		if (VectorSource(style) is not { } vector
			|| style["layers"] is not JsonArray layers
			|| style["glyphs"]?.GetValue<string>() is not { } glyphs
			|| (tileJson["tiles"] as JsonArray)?.FirstOrDefault()?.GetValue<string>() is not { } tiles
			|| tiles.Split('/') is not { Length: > 4 } parts
			|| Array.IndexOf(parts, "{z}") is not (> 0 and var z))
		{
			return null;
		}

		// The dated folder of the tiles: a new one is a new map.
		string edition = string.Concat(parts[z - 1].Where(c => char.IsAsciiLetterOrDigit(c) || c == '_'));
		string folder = $"{Address}{edition}/";
		HashSet<string> fonts = [with(StringComparer.Ordinal)];
		List<(string Url, string Path)> files = [];

		foreach (JsonObject layer in layers.OfType<JsonObject>().ToList())
		{
			if (layer["source"]?.GetValue<string>() is { } source && source != vector.Name)
			{
				layers.Remove(layer);

				continue;
			}

			if (layer["layout"] is not JsonObject layout) continue;

			if (layout["text-field"] is { } text && text.ToJsonString().Contains("name", StringComparison.Ordinal))
			{
				layout["text-field"] = JsonNode.Parse("""["coalesce",["get","name:latin"],["get","name"]]""");
			}

			if (layout["text-font"] is JsonArray font) fonts.Add(string.Join(',', font.Select(name => name?.ToString())));
		}

		foreach (string font in fonts)
		{
			foreach (int first in _letters)
			{
				string range = $"{first}-{first + 255}";

				files.Add((glyphs.Replace("{fontstack}", Uri.EscapeDataString(font)).Replace("{range}", range), $"{edition}/fonts/{font}/{range}.pbf"));
			}
		}

		if (style["sprite"] is JsonValue sprite && sprite.GetValue<string>() is { } pictures)
		{
			files.AddRange(((string[])[".json", ".png", "@2x.json", "@2x.png"]).Select(end => (pictures + end, $"{edition}/sprite{end}")));

			style["sprite"] = folder + "sprite";
		}

		style["glyphs"] = folder + "fonts/{fontstack}/{range}.pbf";
		style["sources"] =
			new JsonObject
			{
				[vector.Name] = new JsonObject
				{
					["type"] = "vector",
					["tiles"] = new JsonArray((JsonNode)folder + "tiles/{z}/{x}/{y}.pbf"),
					["minzoom"] = MinZoom,
					["maxzoom"] = MaxZoom,
					// The engines ask for tiles that touch the box and no others: exactly the kept ones.
					["bounds"] = new JsonArray((JsonNode)West, (JsonNode)South, (JsonNode)East, (JsonNode)North)
				}
			};

		return new CityStyle(style.ToJsonString(), edition, tiles, files);
	}

	private static (string Name, JsonObject Source)? VectorSource(JsonObject style)
	{
		foreach ((string name, JsonNode? node) in style["sources"] as JsonObject ?? [])
		{
			if (node is JsonObject source && source["type"]?.GetValue<string>() == "vector") return (name, source);
		}

		return null;
	}

	private static (int X, int Y) TileOf(double latitude, double longitude, int zoom)
	{
		double tiles = 1L << zoom;
		double radians = latitude * Math.PI / 180;

		return ((int)((longitude + 180) / 360 * tiles),
			(int)((1 - Math.Asinh(Math.Tan(radians)) / Math.PI) / 2 * tiles));
	}
}

/// <summary>The kept style, the edition of its tiles, where they are loaded from ({z}/{x}/{y}), and the other files it needs.</summary>
public sealed record CityStyle(string Json, string Edition, string TileUrl, IReadOnlyList<(string Url, string Path)> Files)
{
	/// <summary>The address a tile is loaded from and its place on the device.</summary>
	public (string Url, string Path) FileOf((int Zoom, int X, int Y) tile)
	{
		string address = FormattableString.Invariant($"{tile.Zoom}/{tile.X}/{tile.Y}");

		return (TileUrl.Replace("{z}/{x}/{y}", address), $"{Edition}/tiles/{address}.pbf");
	}
}
