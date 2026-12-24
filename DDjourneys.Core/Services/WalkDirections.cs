using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using DDjourneys.Core.Api;
using DDjourneys.Core.Diagnostics;
using DDjourneys.Core.Models;

namespace DDjourneys.Core.Services;

public enum WalkTurn
{
	Straight = 0,
	SlightLeft,
	Left,
	SharpLeft,
	SlightRight,
	Right,
	SharpRight
}

/// <summary>
/// What a step of a walk goes along. A track is named by its bare number, a platform by its STOP: "Kirschenstraße" is
/// then no street, so its name is never shown. A crossing has traffic lights.
/// </summary>
public enum WalkWay
{
	Street = 0,
	Stairs,
	Track,
	Platform,
	Crossing
}

/// <summary>Which way a walk sets off, seen from the vehicle that brought one there.</summary>
public enum WalkStart
{
	Ahead = 0,
	Back,
	Left,
	Right
}

/// <summary>One step of a walk: turn, then follow the way (its name, empty when the map has none) for so many metres.</summary>
public sealed record WalkStep(WalkTurn Turn, string Name, int Meters, WalkWay Way = WalkWay.Street)
{
	/// <summary>
	/// The way is called like the stop: its platform, or the street the stop is named after. Someone who has just got off
	/// would look for the street sign, so the name says nothing there.
	/// </summary>
	public bool IsNamedLike(string? stop)
	{
		string[] way = WordsOf(Name), place = WordsOf(stop ?? string.Empty);
		(string[] few, string[] many) = way.Length <= place.Length ? (way, place) : (place, way);

		return few.Length > 0 && few.All(word => many.Contains(word, StringComparer.OrdinalIgnoreCase));
	}

	/// <summary>The words of a name without the kind of station: "S-Bahnhof Mitte" and "S-Bf. Mitte" are one place.</summary>
	private static string[] WordsOf(string name) =>
		[.. name.Split([' ', ',', '(', ')'], StringSplitOptions.RemoveEmptyEntries)
			.Where(static word => word.TrimEnd('.').ToLowerInvariant() is not ("s-bahnhof" or "s-bf" or "bahnhof" or "bf" or "bhf" or "hp" or "haltepunkt"))];
}

/// <summary>
/// A described walk: its steps (none when the server knows no way) and how long it takes, when it says so. The first
/// step has no turn that means anything: <paramref name="Heading"/> is the compass direction it sets off in.
/// </summary>
public sealed record WalkPath(IReadOnlyList<WalkStep> Steps, TimeSpan? Duration = null, int? Heading = null)
{
	public int Meters => Steps.Sum(step => step.Meters);

	/// <summary>Where it sets off for someone who arrived in the direction <paramref name="travel"/>; null when either is unknown.</summary>
	public WalkStart? StartFrom(double? travel) =>
		Heading - travel is not { } turn ? null
			: (((turn % 360) + 360) % 360) switch
			{
				<= 45 or >= 315 => WalkStart.Ahead,
				< 135 => WalkStart.Right,
				<= 225 => WalkStart.Back,
				_ => WalkStart.Left
			};
}

/// <summary>
/// Turn-by-turn directions for a walk between two points, from the VVO's public journey planner server. It needs the
/// two ends only, so it serves the walks of every provider.
/// </summary>
public sealed partial class WalkDirections(ApiClient apiClient)
{
	private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

	/// <summary>Nobody follows a turn after a few steps: a shorter piece belongs to the one after it.</summary>
	private const int ShortestStep = 15;

	private const int MostSteps = 8;

	private readonly TtlCache<WalkPath> _walks = new(TimeSpan.FromHours(1));

	/// <summary>
	/// The request of one walk. Both walking options are needed: without them the server answers a walk that a vehicle
	/// can replace with the vehicle alone.
	/// </summary>
	/// <param name="language">"de" or "en": the words for ways without a name ("service road").</param>
	public static string Query(double fromLatitude, double fromLongitude, double toLatitude, double toLongitude, string language) =>
		"outputFormat=rapidJSON&coordOutputFormat=WGS84%5Bdd.ddddd%5D&locationServerActive=1"
		+ $"&type_origin=coord&name_origin={Point(fromLatitude, fromLongitude)}"
		+ $"&type_destination=coord&name_destination={Point(toLatitude, toLongitude)}"
		+ "&calcNumberOfTrips=1&itOptionsActive=1&trITMOTvalue100=60"
		+ $"&genC=0&genMaps=0&noElevationProfile=1&noElevationSummary=1&language={language}";

	/// <summary>The walk; without steps when the server knows none. A failed request throws.</summary>
	public async Task<WalkPath> GetAsync(double fromLatitude, double fromLongitude, double toLatitude,
		double toLongitude, string language, CancellationToken cancellationToken = default)
	{
		string query = Query(fromLatitude, fromLongitude, toLatitude, toLongitude, language);

		return await _walks.GetOrFetchAsync(
			query,
			async () => Parse(
				await apiClient.GetAsync($"{InterfaceSchemas.VvoEfaUrl}?{query}", Timeout, cancellationToken).ConfigureAwait(false)),
			walk => walk.Steps.Count > 0).ConfigureAwait(false);
	}

	/// <summary>
	/// The path of the one journey that is nothing but a footpath, as few steps as one can follow: straight stretches of
	/// one way are one step, and very short pieces (but no stairs) are part of their neighbour. The metres always add up.
	/// </summary>
	public static WalkPath Parse(string json)
	{
		JsonNode? walk = null;

		try
		{
			walk = (JsonNode.Parse(json)?["journeys"] as JsonArray)?
				.Select(journey => journey?["legs"] as JsonArray)
				.Where(legs => legs is { Count: 1 } && Number(legs[0]?["transportation"]?["product"]?["class"]) is 99 or 100)
				.Select(legs => legs![0])
				.FirstOrDefault(leg => leg?["pathDescriptions"] is JsonArray { Count: > 0 });
		}
		catch (Exception ex) when (ex is JsonException or InvalidOperationException)
		{
			DiagnosticLog.Write($"[Walk] the answer cannot be read: {ex.Message}");
		}

		List<Piece> pieces = [];
		int turn = 0;

		foreach (JsonNode? part in walk?["pathDescriptions"] as JsonArray ?? [])
		{
			int meters = Number(part?["distance"]);
			turn = Normal(turn + DegreesOf(Text(part?["turnDirection"])));

			// A turn without a way (between two levels) belongs to the way after it.
			if (meters <= 0) continue;

			string name = RoadNumberRx().Replace(Text(part?["name"]), string.Empty).Trim();

			pieces.Add(new(turn, name, meters, KindOf(part?["properties"], name), part?["skyDirection"] is { } sky ? Number(sky) : null));
			JoinStraight(pieces, pieces.Count - 1);
			turn = 0;
		}

		while (pieces.Count > 1)
		{
			Piece shortest = pieces.MinBy(piece => piece.Kind == WalkWay.Stairs ? int.MaxValue : piece.Meters);

			if (shortest.Kind == WalkWay.Stairs || (shortest.Meters >= ShortestStep && pieces.Count <= MostSteps)) break;

			int i = pieces.IndexOf(shortest);

			if (i == pieces.Count - 1)
			{
				pieces[i - 1] = pieces[i - 1] with { Meters = pieces[i - 1].Meters + shortest.Meters };
				pieces.RemoveAt(i);
			}
			else
			{
				// Both turns together: left and right again after three metres is straight on. The longer part names the
				// step, if it has a name; stairs always do.
				Piece next = pieces[i + 1];
				bool keep = next.Kind != WalkWay.Stairs && shortest.Name.Length > 0 && (next.Name.Length == 0 || shortest.Meters > next.Meters);

				pieces[i] = (keep ? shortest : next) with { Degrees = Normal(shortest.Degrees + next.Degrees), Meters = shortest.Meters + next.Meters, Heading = next.Heading ?? shortest.Heading };
				pieces.RemoveAt(i + 1);
				JoinStraight(pieces, i);
			}
		}

		int seconds = Number(walk?["duration"]);

		return new(
			[.. pieces.Select(piece => new WalkStep(TurnOf(piece.Degrees), piece.Name, piece.Meters, piece.Kind))],
			seconds > 0 ? TimeSpan.FromSeconds(seconds) : null,
			pieces.Count > 0 ? pieces[0].Heading : null);
	}

	/// <summary>
	/// A part of the way while the steps are put together: the turn before it in degrees (right is positive) and its
	/// compass direction.
	/// </summary>
	private readonly record struct Piece(int Degrees, string Name, int Meters, WalkWay Kind, int? Heading);

	/// <summary>Straight on along the same way (or one without a name) is no step of its own. Stairs always are.</summary>
	private static void JoinStraight(List<Piece> pieces, int i)
	{
		if (i == 0 || pieces[i].Degrees != 0) return;
		if (pieces[i].Name.Length > 0 && (pieces[i].Name, pieces[i].Kind) != (pieces[i - 1].Name, pieces[i - 1].Kind)) return;
		if (pieces[i].Kind == WalkWay.Stairs || pieces[i - 1].Kind == WalkWay.Stairs) return;

		pieces[i - 1] = pieces[i - 1] with { Meters = pieces[i - 1].Meters + pieces[i].Meters };
		pieces.RemoveAt(i);
	}

	private static WalkWay KindOf(JsonNode? properties, string name)
	{
		// Each is one word or a list of them: ["HIKING_TRAIL","TRAFFICLIGHT"].
		string kinds = $"{properties?["INDOOR_TYPE"]} {properties?["OUTDOOR_TYPE"]}";

		return kinds.Contains("STAIRS", StringComparison.Ordinal) ? WalkWay.Stairs
			: kinds.Contains("TRAFFICLIGHT", StringComparison.Ordinal) ? WalkWay.Crossing
			: !kinds.Contains("PLATFORM_WAY", StringComparison.Ordinal) ? WalkWay.Street
			: name.Length is > 0 and <= 3 && char.IsAsciiDigit(name[0]) ? WalkWay.Track
			: WalkWay.Platform;
	}

	private static int Normal(int degrees) => degrees > 180 ? degrees - 360 : degrees < -180 ? degrees + 360 : degrees;

	private static int DegreesOf(string direction) =>
		direction switch
		{
			"SHARP_LEFT" => -135,
			"LEFT" => -90,
			"SLIGHT_LEFT" => -45,
			"SLIGHT_RIGHT" => 45,
			"RIGHT" => 90,
			"SHARP_RIGHT" => 135,
			_ => 0
		};

	private static WalkTurn TurnOf(int degrees) =>
		degrees switch
		{
			<= -135 => WalkTurn.SharpLeft,
			-90 => WalkTurn.Left,
			-45 => WalkTurn.SlightLeft,
			45 => WalkTurn.SlightRight,
			90 => WalkTurn.Right,
			>= 135 => WalkTurn.SharpRight,
			_ => WalkTurn.Straight
		};

	private static string Text(JsonNode? node) =>
		node is JsonValue value && value.TryGetValue(out string? text) ? text ?? string.Empty : string.Empty;

	private static int Number(JsonNode? node) =>
		node is JsonValue value && value.TryGetValue(out double number) ? (int)Math.Round(number) : 0;

	private static string Point(double latitude, double longitude) =>
		string.Create(CultureInfo.InvariantCulture, $"{longitude:F5}:{latitude:F5}:WGS84%5Bdd.ddddd%5D");

	/// <summary>"Dölzschener Straße/K 6276": the road's administrative number says nothing to a walker.</summary>
	[GeneratedRegex(@"\s*/\s*[ABSK] ?\d+\b")]
	private static partial Regex RoadNumberRx();
}
