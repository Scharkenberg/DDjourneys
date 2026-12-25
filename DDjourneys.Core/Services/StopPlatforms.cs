using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using DDjourneys.Core.Api;
using DDjourneys.Core.Diagnostics;
using DDjourneys.Core.Models;
using DDjourneys.Core.Providers.Vvo;

namespace DDjourneys.Core.Services;

public enum StopPlatformKind
{
	/// <summary>Where a tram or bus stops.</summary>
	Platform = 0,

	/// <summary>Railway tracks; two at one island are one ("3/4").</summary>
	Track,

	/// <summary>A ferry's landing stage; it has no number people know.</summary>
	Pier,

	/// <summary>Only used by replacement services (91 to 99).</summary>
	Replacement
}

/// <summary>One place of a stop where vehicles stop. <paramref name="Number"/> is what signs and boards call it.</summary>
public sealed record StopPlatform(string Id, string Number, StopPlatformKind Kind, double Latitude, double Longitude);

/// <summary>
/// The exact places of a stop's platforms, tracks and piers, from the VVO's public journey planner server. It is asked by
/// position (one small answer, about 8 KB for a big stop), so it serves the stops of every provider.
/// </summary>
public sealed partial class StopPlatforms(ApiClient apiClient)
{
	private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

	/// <summary>The far ends of the central station lie about 260 m from its middle.</summary>
	private const int Radius = 350;

	/// <summary>Two tracks this close share an island, and a replacement stop this close stands at the platform itself (metres).</summary>
	private const double Together = 25;

	/// <summary>A stop the server does not know by its id is the one whose platform is nearest, up to this far (metres).</summary>
	private const double Nearby = 100;

	private readonly TtlCache<IReadOnlyList<StopPlatform>> _known = new(TimeSpan.FromHours(12));

	public static string Query(double latitude, double longitude) =>
		string.Create(CultureInfo.InvariantCulture, $"coord={longitude:F6}%3A{latitude:F6}%3AWGS84%5Bdd.ddddd%5D")
		+ $"&inclFilter=1&type_1=BUS_POINT&radius_1={Radius}&max=100&outputFormat=rapidJSON&coordOutputFormat=WGS84%5Bdd.ddddd%5D";

	/// <summary>The platforms of the stop; none when the server knows none (or the stop has no position). A failed request throws.</summary>
	public async Task<IReadOnlyList<StopPlatform>> GetAsync(Location stop, CancellationToken cancellationToken = default)
	{
		if (stop is not { Latitude: { } latitude, Longitude: { } longitude }) return [];

		string query = Query(latitude, longitude);

		return await _known.GetOrFetchAsync(
			$"{stop.Id}|{query}",
			async () => Parse(
				await apiClient.GetAsync($"{InterfaceSchemas.VvoEfaCoordUrl}?{query}", Timeout, cancellationToken).ConfigureAwait(false),
				stop.Id, latitude, longitude),
			platforms => platforms.Count > 0).ConfigureAwait(false);
	}

	/// <summary>
	/// The points of the one stop meant: by its id (a VVO number and a DHID name the same stop), else the stop of the point
	/// nearest to the position. Neighbouring stops are in every answer.
	/// </summary>
	public static IReadOnlyList<StopPlatform> Parse(string json, string? stopId, double latitude, double longitude)
	{
		List<(string Stop, StopPlatform Platform)> points = [];

		try
		{
			foreach (JsonNode? point in JsonNode.Parse(json)?["locations"] as JsonArray ?? [])
			{
				JsonNode? facts = point?["properties"];
				string id = Text(point?["id"]);
				string stop = Text(facts?["STOP_GLOBAL_ID"]);

				if (id.Length == 0 || stop.Length == 0 || point?["coord"] is not JsonArray { Count: >= 2 } at) continue;

				(StopPlatformKind kind, string number) = Read(id, Text(facts?["IDENTIFIER"]), Text(facts?["STOP_POINT_CHARACTERISTICS"]));

				if (number.Length > 0 || kind == StopPlatformKind.Pier) points.Add((stop, new(id, number, kind, at[0]!.GetValue<double>(), at[1]!.GetValue<double>())));
			}
		}
		catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
		{
			DiagnosticLog.Write($"[Platforms] the answer cannot be read: {ex.Message}");
		}

		if (points.Count == 0) return [];

		string? wanted = VvoZonePlans.VvoIdOf(stopId);
		string? own = points.Find(point => wanted is not null && VvoZonePlans.VvoIdOf(point.Stop) == wanted).Stop;

		if (own is null)
		{
			(string stop, StopPlatform nearest) = points.MinBy(point => GeoMath.DistanceMeters(latitude, longitude, point.Platform.Latitude, point.Platform.Longitude));

			if (GeoMath.DistanceMeters(latitude, longitude, nearest.Latitude, nearest.Longitude) > Nearby) return [];

			own = stop;
		}

		return Tidy([.. points.Where(point => point.Stop == own).Select(point => point.Platform)]);
	}

	/// <summary>The number on the sign: "Gl.10" is track 10 (the id says "Gleis13"), "91" a replacement stop.</summary>
	private static (StopPlatformKind Kind, string Number) Read(string id, string sign, string characteristics)
	{
		if (id.EndsWith(":Faehre", StringComparison.OrdinalIgnoreCase)) return (StopPlatformKind.Pier, string.Empty);

		Match track = TrackRx().Match(sign);

		if (track.Success || characteristics == "Gleis") return (StopPlatformKind.Track, track.Success ? track.Groups[1].Value : sign);

		return (int.TryParse(sign, out int number) && number is >= 91 and <= 99 ? StopPlatformKind.Replacement : StopPlatformKind.Platform, sign);
	}

	/// <summary>In the order of their numbers, the two tracks of one island as one, no replacement stop on top of a platform.</summary>
	private static List<StopPlatform> Tidy(List<StopPlatform> platforms)
	{
		List<StopPlatform> tidy = [];

		foreach (StopPlatform next in platforms.OrderBy(platform => platform.Kind).ThenBy(platform => platform.Number, LineOrder.Instance))
		{
			if (next.Kind == StopPlatformKind.Replacement && tidy.Exists(other => IsNear(other, next))) continue;

			if (next.Kind == StopPlatformKind.Track && tidy is [.., { Kind: StopPlatformKind.Track } last] && IsNear(last, next)
				&& AreaOf(last) == AreaOf(next) && !last.Number.Contains('/', StringComparison.Ordinal))
			{
				tidy[^1] = last with
				{
					Number = $"{last.Number}/{next.Number}",
					Latitude = (last.Latitude + next.Latitude) / 2,
					Longitude = (last.Longitude + next.Longitude) / 2
				};

				continue;
			}

			tidy.Add(next);
		}

		return tidy;

		static bool IsNear(StopPlatform a, StopPlatform b) => GeoMath.DistanceMeters(a.Latitude, a.Longitude, b.Latitude, b.Longitude) < Together;

		static string AreaOf(StopPlatform platform) => platform.Id.Split(':') is [_, _, _, var area, ..] ? area : string.Empty;
	}

	private static string Text(JsonNode? node) => node is JsonValue value && value.TryGetValue(out string? text) ? text.Trim() : string.Empty;

	[GeneratedRegex(@"^Gl\.?\s*(\w+)$")]
	private static partial Regex TrackRx();
}
