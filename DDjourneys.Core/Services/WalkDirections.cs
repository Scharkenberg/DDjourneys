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
/// then no street, so its name is never shown. A crossing has traffic lights and carries the name of the street it
/// crosses, when that is known. A passage leads through a building. An access road is what the map calls "Wirtschaftsweg".
/// </summary>
public enum WalkWay
{
	Street = 0,
	Stairs,
	Track,
	Platform,
	Crossing,
	Passage,
	Access
}

/// <summary>A side, seen by the walker: where a walk sets off after a vehicle or out of a house, where its goal lies.</summary>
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

	/// <summary>The way itself, for a map; empty when the server gave none.</summary>
	public IReadOnlyList<(double Latitude, double Longitude)> Line { get; init; } = [];

	/// <summary>Left or right out of the house it starts at; null when the start lies on the way or right ahead of it.</summary>
	public WalkStart? OutOfHouse { get; init; }

	/// <summary>The side the goal is on at the end; null when it lies ahead.</summary>
	public WalkStart? Goal { get; init; }

	/// <summary>Where it sets off for someone who arrived in the direction <paramref name="travel"/>; null when either is unknown.</summary>
	public WalkStart? StartFrom(double? travel) =>
		Heading - travel is { } turn ? SideOf(turn) : null;

	/// <summary>The side a turn of so many degrees leads to (right is positive).</summary>
	internal static WalkStart SideOf(double turn) =>
		(((turn % 360) + 360) % 360) switch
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

	/// <summary>From here on the way off a platform is said (metres).</summary>
	private const int WayOffPlatform = 8;

	private const int MostSteps = 8;

	/// <summary>The widest street a few metres off it and back onto it can only mean crossing (metres).</summary>
	private const int StreetWidth = 30;

	/// <summary>How far a house or a goal must lie beside the way before its side is said (metres): closer, the map's own error decides.</summary>
	private const double Beside = 5;

	private readonly TtlCache<WalkPath> _walks = new(TimeSpan.FromHours(1));

	/// <summary>
	/// The request of one walk. Both walking options are needed: without them the server answers a walk that a vehicle
	/// can replace with the vehicle alone.
	/// </summary>
	/// <param name="language">"de" or "en": the words for ways without a name ("service road").</param>
	/// <param name="pace">Sent as the share of the normal walking time (125 = a quarter longer), like the app's own factor.</param>
	public static string Query(double fromLatitude, double fromLongitude, double toLatitude, double toLongitude, string language,
		WalkingPace pace = WalkingPace.Normal) =>
		"outputFormat=rapidJSON&coordOutputFormat=WGS84%5Bdd.ddddd%5D&locationServerActive=1"
		+ $"&type_origin=coord&name_origin={Point(fromLatitude, fromLongitude)}"
		+ $"&type_destination=coord&name_destination={Point(toLatitude, toLongitude)}"
		+ "&calcNumberOfTrips=1&itOptionsActive=1&trITMOTvalue100=60"
		+ $"&genC=1&genMaps=0&noElevationProfile=1&noElevationSummary=1&language={language}"
		+ (pace == WalkingPace.Normal ? string.Empty
			: string.Create(CultureInfo.InvariantCulture, $"&changeSpeed={JourneyFeasibility.PaceFactor(pace) * 100:F0}"));

	/// <summary>The walk; without steps when the server knows none. A failed request throws.</summary>
	public async Task<WalkPath> GetAsync(double fromLatitude, double fromLongitude, double toLatitude,
		double toLongitude, string language, WalkingPace pace = WalkingPace.Normal, CancellationToken cancellationToken = default)
	{
		string query = Query(fromLatitude, fromLongitude, toLatitude, toLongitude, language, pace);

		return await _walks.GetOrFetchAsync(
			query,
			async () => Parse(
				await apiClient.GetAsync($"{InterfaceSchemas.VvoEfaUrl}?{query}", Timeout, cancellationToken).ConfigureAwait(false),
				(fromLatitude, fromLongitude), (toLatitude, toLongitude)),
			walk => walk.Steps.Count > 0).ConfigureAwait(false);
	}

	/// <summary>The way when it was asked for before and is still kept; null when it would have to be fetched.</summary>
	public WalkPath? Kept(double fromLatitude, double fromLongitude, double toLatitude, double toLongitude, string language, WalkingPace pace = WalkingPace.Normal) =>
		_walks.TryGet(Query(fromLatitude, fromLongitude, toLatitude, toLongitude, language, pace), out WalkPath way) ? way : null;

	/// <summary>
	/// The path of the one journey that is nothing but a footpath, as few steps as one can follow: straight stretches of
	/// one way are one step, and very short pieces (but no stairs and no crossings) are part of their neighbour. A corner
	/// the server does not mention is a turn like any other. The metres always add up.
	/// </summary>
	/// <param name="from">Where the walk was asked from and to: what lies beside the way at its ends (a house, a door).</param>
	public static WalkPath Parse(string json, (double Latitude, double Longitude)? from = null, (double Latitude, double Longitude)? to = null)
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

		List<(double Latitude, double Longitude)> line =
			[.. (walk?["coords"] as JsonArray ?? []).OfType<JsonArray>().Where(point => point.Count >= 2).Select(point => (Real(point[0]), Real(point[1])))];
		List<Piece> pieces = [];
		int turn = 0;
		int goal = 0;
		string street = string.Empty;

		foreach (JsonNode? part in walk?["pathDescriptions"] as JsonArray ?? [])
		{
			int meters = Number(part?["distance"]);
			turn = Normal(turn + DegreesOf(Text(part?["turnDirection"])));

			// A turn without a way (between two levels) belongs to the way after it.
			if (meters <= 0) continue;

			string name = RoadNumberRx().Replace(Text(part?["name"]), string.Empty).Trim();
			WalkWay kind = KindOf(part?["properties"], name);

			// "Footpath" is what a way without a name is called anyway.
			if (name is "Fußweg" or "shared-use path" or "sidewalk") name = string.Empty;

			// At a right angle to the street one walked along, a crossing leads across that very street.
			if (kind == WalkWay.Crossing)
			{
				name = Math.Abs(turn) == 90 ? street : string.Empty;
			}

			// Off a street onto that very street again, at a right angle and for a few metres: that leads across it
			// (Adlergasse 6 > Weißeritzstraße: 186 m along Friedrichstraße, then "left, Friedrichstraße, 15 m").
			if (kind == WalkWay.Street && name.Length > 0 && meters <= StreetWidth && Math.Abs(turn) == 90
				&& pieces is [.., { Kind: WalkWay.Street } before] && before.Name == name)
			{
				kind = WalkWay.Crossing;
			}

			// A footpath may be named after a stop: only a real street is one to cross.
			street = kind == WalkWay.Street && !KindsOf(part?["properties"]).Contains("HIKING_TRAIL", StringComparison.Ordinal) ? name : string.Empty;

			int first = Number(part?["fromCoordsIndex"]);
			int last = Number(part?["toCoordsIndex"]);
			int? heading = part?["skyDirection"] is { } sky ? Number(sky) : null;

			Add(pieces, new(turn, name, meters, kind, heading), first >= 0 && last > first && last < line.Count ? line[first..(last + 1)] : []);
			turn = 0;
		}

		while (pieces.Count > 1)
		{
			// The few metres off a platform are how one leaves it, often across the tracks: they stay a step.
			Piece shortest = pieces.Where((piece, at) => !IsLandmark(piece.Kind) && !(at > 0 && at < pieces.Count - 1 && pieces[at - 1].Kind == WalkWay.Platform && piece.Reach >= WayOffPlatform))
				.OrderBy(piece => piece.Reach).FirstOrDefault();

			if (shortest.Meters == 0 || (shortest.Reach >= ShortestStep && pieces.Count <= MostSteps)) break;

			int i = pieces.IndexOf(shortest);

			if (i == pieces.Count - 1)
			{
				// The last few steps are no way of their own, but they lead to the side the goal is on.
				pieces[i - 1] = pieces[i - 1] with { Meters = pieces[i - 1].Meters + shortest.Meters };
				pieces.RemoveAt(i);
				goal = Normal(goal + shortest.Degrees);
			}
			else
			{
				// Both turns together: left and right again after three metres is straight on. The longer part names the
				// step, if it has a name; stairs, crossings and passages always do.
				Piece next = pieces[i + 1];
				bool keep = !IsLandmark(next.Kind) && next.Kind != WalkWay.Passage && shortest.Name.Length > 0 && shortest.Meters > next.Meters;

				Piece both = (keep ? shortest : next) with
				{
					From = shortest.From,
					Degrees = Normal(shortest.Degrees + next.Degrees), Meters = shortest.Meters + next.Meters, To = next.To,
					Heading = next.Heading ?? shortest.Heading, Into = shortest.Reach < ShortestStep ? next.Into : shortest.Into, Out = next.Out
				};

				pieces[i] = i > 0 ? both with { Degrees = TurnBetween(pieces[i - 1], both) } : both;
				pieces.RemoveAt(i + 1);
				JoinStraight(pieces, i);
			}
		}

		for (int i = pieces.Count - 1; i > 0; i--)
		{
			pieces[i] = pieces[i] with { Degrees = TurnBetween(pieces[i - 1], pieces[i]) };
			JoinStraight(pieces, i);
		}

		int seconds = Number(walk?["duration"]);

		return new(
			[.. pieces.Select(piece => new WalkStep(TurnOf(piece.Degrees), piece.Name, piece.Meters, piece.Kind))],
			seconds > 0 ? TimeSpan.FromSeconds(seconds) : null,
			pieces.Count > 0 ? pieces[0].Heading : null)
		{
			Line = line,
			OutOfHouse =
				line.Count > 1 && pieces is [{ Heading: { } setOff }, ..] && from is { } house && LiesBeside(house, line[0])
					? LeftOrRight(setOff - Bearing(house, line[0])) : null,
			Goal =
				goal != 0 ? LeftOrRight(goal)
					: to is { } door && GeoMath.HeadingAtEnd(line, 10) is { } arriving && LiesBeside(line[^1], door)
						? LeftOrRight(Bearing(line[^1], door) - arriving) : null
		};
	}

	private static WalkStart? LeftOrRight(double turn) => WalkPath.SideOf(turn) is var side and (WalkStart.Left or WalkStart.Right) ? side : null;

	/// <summary>Beside the way, not on it and not somewhere else.</summary>
	private static bool LiesBeside((double Latitude, double Longitude) one, (double Latitude, double Longitude) other) =>
		GeoMath.DistanceMeters(one.Latitude, one.Longitude, other.Latitude, other.Longitude) is >= Beside and <= 60;

	private static double Bearing((double Latitude, double Longitude) from, (double Latitude, double Longitude) to) =>
		GeoMath.Bearing(from.Latitude, from.Longitude, to.Latitude, to.Longitude);

	/// <summary>
	/// A part of the way while the steps are put together: the turn before it in degrees (right is positive) and its
	/// compass direction. Its path, when there is one, begins and ends in the directions <see cref="Into"/> and <see cref="Out"/>.
	/// </summary>
	private readonly record struct Piece(int Degrees, string Name, int Meters, WalkWay Kind, int? Heading)
	{
		public double? Into { get; init; }
		public double? Out { get; init; }
		public (double Latitude, double Longitude)? From { get; init; }
		public (double Latitude, double Longitude)? To { get; init; }

		/// <summary>How far it leads: a few metres there and back lead nowhere.</summary>
		public double Reach =>
			Meters <= 2 * ShortestStep && From is { } from && To is { } to
				? Math.Min(Meters, GeoMath.DistanceMeters(from.Latitude, from.Longitude, to.Latitude, to.Longitude)) : Meters;
	}

	/// <summary>
	/// The turn one makes, by the path: the server leaves out corners of a few metres, so its words added up said "left"
	/// where the way goes straight on (Kirschenstraße > Espenstraße). Its words count at stairs and crossings and without a path.
	/// </summary>
	private static int TurnBetween(Piece before, Piece piece)
	{
		if (IsLandmark(before.Kind) || IsLandmark(piece.Kind) || Math.Min(before.Reach, piece.Reach) < ShortestStep || piece.Into - before.Out is not { } difference) return piece.Degrees;

		double turn = Math.IEEERemainder(difference, 360);

		return Math.Sign(turn) * Math.Abs(turn) switch { < 22.5 => 0, < 67.5 => 45, < 112.5 => 90, _ => 135 };
	}

	/// <summary>
	/// A piece of the way, cut where it turns a corner of its own: the server words the turns between its pieces only, and
	/// one of them can lead 20 metres one way and 70 the other.
	/// </summary>
	private static void Add(List<Piece> pieces, Piece piece, List<(double Latitude, double Longitude)> way)
	{
		if (!IsLandmark(piece.Kind) && CornerOf(way) is (var at, var share, var degrees, var heading))
		{
			int before = (int)Math.Round(piece.Meters * share);

			Add(pieces, piece with { Meters = before }, way[..(at + 1)]);
			Add(pieces, piece with { Meters = piece.Meters - before, Degrees = degrees, Heading = heading }, way[at..]);

			return;
		}

		if (way.Count > 1)
		{
			double[] along = Along(way);
			double length = along[^1];

			// The hooks at both ends (onto the pavement, round a kerb) are no direction.
			double hook = length > 30 ? 5 : 0;

			piece = piece with
			{
				From = way[0], To = way[^1],
				Into = Bearing(PointAt(way, along, hook), PointAt(way, along, hook + 20)),
				Out = Bearing(PointAt(way, along, length - hook - 20), PointAt(way, along, length - hook))
			};
		}

		pieces.Add(piece);
		JoinStraight(pieces, pieces.Count - 1);
	}

	/// <summary>The metres from the start to every point of a way.</summary>
	private static double[] Along(List<(double Latitude, double Longitude)> way)
	{
		double[] along = new double[way.Count];

		for (int i = 1; i < way.Count; i++)
		{
			along[i] = along[i - 1] + GeoMath.DistanceMeters(way[i - 1].Latitude, way[i - 1].Longitude, way[i].Latitude, way[i].Longitude);
		}

		return along;
	}

	/// <summary>The point so many metres along a way, or its nearer end.</summary>
	private static (double Latitude, double Longitude) PointAt(List<(double Latitude, double Longitude)> way, double[] along, double meters)
	{
		int next = Array.FindIndex(along, distance => distance >= meters);

		if (next < 0) return way[^1];
		if (next == 0) return way[0];

		double part = (meters - along[next - 1]) / (along[next] - along[next - 1]);

		return (way[next - 1].Latitude + part * (way[next].Latitude - way[next - 1].Latitude),
			way[next - 1].Longitude + part * (way[next].Longitude - way[next - 1].Longitude));
	}

	/// <summary>
	/// The sharpest corner inside a way, when it is about a right angle: its point, the share of the way before it, the turn
	/// and the direction after it. Looked at over 20 metres to both sides: the map draws corners round, and over 12 a real
	/// one (Kapellenweg) measured only 65 degrees.
	/// </summary>
	private static (int At, double Share, int Degrees, int Heading)? CornerOf(List<(double Latitude, double Longitude)> way)
	{
		const double Nearest = 5, Look = 20;

		if (way.Count < 3) return null;

		double[] along = Along(way);

		(int At, double Share, int Degrees, int Heading)? corner = null;
		double sharpest = 67.5;

		for (int i = 1; i < way.Count - 1; i++)
		{
			if (along[i] < Nearest || along[^1] - along[i] < Nearest) continue;

			double after = Bearing(way[i], PointAt(way, along, along[i] + Look));
			double turn = Math.IEEERemainder(after - Bearing(PointAt(way, along, along[i] - Look), way[i]), 360);

			if (Math.Abs(turn) <= sharpest) continue;

			sharpest = Math.Abs(turn);
			corner = (i, along[i] / along[^1], Math.Sign(turn) * (sharpest < 112.5 ? 90 : 135), (int)Math.Round(after) % 360);
		}

		return corner;
	}

	/// <summary>Stairs and crossings: one looks for them, so they stay steps of their own however short.</summary>
	private static bool IsLandmark(WalkWay kind) => kind is WalkWay.Stairs or WalkWay.Crossing;

	/// <summary>Straight on along the same way (or one without a name) is no step of its own, nor is a footpath's slight bend.</summary>
	private static void JoinStraight(List<Piece> pieces, int i)
	{
		if (i == 0) return;

		(Piece before, Piece piece) = (pieces[i - 1], pieces[i]);
		bool same = (piece.Name, piece.Kind) == (before.Name, before.Kind);

		bool bend =
			same && piece is { Name.Length: 0, Kind: WalkWay.Street } && Math.Abs(piece.Degrees) == 45
			&& Math.Abs(Math.IEEERemainder((piece.Heading - before.Heading) ?? 180, 360)) < 30;

		if (piece.Degrees != 0 && !bend) return;
		if (piece.Kind == WalkWay.Stairs || before.Kind == WalkWay.Stairs) return;

		// A platform ends where it ends.
		if (before.Kind == WalkWay.Platform && !same && piece.Reach >= ShortestStep) return;

		// A passage begins and ends where one sees it; a few metres without a name still belong to it.
		if (!same
			&& (piece.Name.Length > 0 || IsLandmark(piece.Kind) || IsLandmark(before.Kind) || piece.Kind == WalkWay.Passage
				|| (before.Kind == WalkWay.Passage && piece.Meters >= ShortestStep))) return;

		pieces[i - 1] = before with
		{
			Meters = before.Meters + piece.Meters, To = piece.To,
			Into = before.Reach < ShortestStep ? piece.Into : before.Into, Out = piece.Reach < ShortestStep ? before.Out : piece.Out
		};
		pieces.RemoveAt(i);
	}

	/// <summary>Each is one word or a list of them: ["HIKING_TRAIL","TRAFFICLIGHT"].</summary>
	private static string KindsOf(JsonNode? properties) => $"{properties?["INDOOR_TYPE"]} {properties?["OUTDOOR_TYPE"]}";

	private static WalkWay KindOf(JsonNode? properties, string name)
	{
		string kinds = KindsOf(properties);

		return kinds.Contains("STAIRS", StringComparison.Ordinal) ? WalkWay.Stairs
			: kinds.Contains("TRAFFICLIGHT", StringComparison.Ordinal) ? WalkWay.Crossing
			: kinds.Contains("BUILDING_WAY", StringComparison.Ordinal) ? WalkWay.Passage
			: name is "Wirtschaftsweg" || name.Equals("service road", StringComparison.OrdinalIgnoreCase) ? WalkWay.Access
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

	private static double Real(JsonNode? node) => node is JsonValue value && value.TryGetValue(out double number) ? number : 0;

	private static string Point(double latitude, double longitude) =>
		string.Create(CultureInfo.InvariantCulture, $"{longitude:F5}:{latitude:F5}:WGS84%5Bdd.ddddd%5D");

	/// <summary>"Dölzschener Straße/K 6276": the road's administrative number says nothing to a walker.</summary>
	[GeneratedRegex(@"\s*/\s*[ABSK] ?\d+\b")]
	private static partial Regex RoadNumberRx();
}
