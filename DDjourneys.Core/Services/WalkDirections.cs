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
/// then no street, so its name is never shown. A crossing carries the name of the street it crosses, when that is known;
/// without one it has traffic lights. A passage leads through a building. An access road is what the map calls "Wirtschaftsweg".
/// </summary>
public enum WalkWay
{
	Street = 0,
	Stairs,
	Track,
	Platform,
	Crossing,
	Passage,
	Access,
	Lift,
	Ramp,
	Zebra,
	Rails,

	/// <summary>Between the road and an end of the walk that lies far from it: no way on the map.</summary>
	OffRoad
}

/// <summary>A side, seen by the walker: where a walk sets off after a vehicle or out of a house, where its goal lies.</summary>
public enum WalkStart
{
	Ahead = 0,
	Back,
	Left,
	Right
}

/// <summary>
/// One step of a walk: turn, then follow the way (its name, empty when the map has none) for so many metres. Stairs and
/// lifts lead up (<paramref name="Rise"/> 1) or down (-1), when the map says so.
/// </summary>
public sealed record WalkStep(WalkTurn Turn, string Name, int Meters, WalkWay Way = WalkWay.Street, int Rise = 0)
{
	/// <summary>
	/// The way is called like the stop: its platform, or the street the stop is named after. Someone who has just got off
	/// would look for the street sign, so the name says nothing there.
	/// </summary>
	public bool IsNamedLike(string? stop)
	{
		if (Name.Contains(" / ", StringComparison.Ordinal)) return false;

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

	/// <summary>The metres between its ends and the road, which the server neither describes nor counts in the time.</summary>
	internal double MetersOffRoad { get; init; }

	/// <summary>A way without stairs was asked for and there is none: this one may have some.</summary>
	public bool MayHaveStairs { get; init; }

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

	/// <summary>So few metres on a street, between two other ways, lead across it.</summary>
	private const int StreetWidth = 15;

	/// <summary>A shorter part without a name belongs to the street it leads straight into (metres).</summary>
	private const int ShortUnnamed = 40;

	/// <summary>A part of the way without a name and this long is said, though it goes straight on (metres).</summary>
	private const int LongUnnamed = 150;

	/// <summary>
	/// The server answers no walk over half an hour, at the pace asked for. From this distance on (metres, as the crow flies)
	/// it is asked at double speed, and the time is reckoned back.
	/// </summary>
	private const double FarWalk = 1000;

	/// <summary>Longer than any tram or bus platform (metres).</summary>
	private const int LongestPlatform = 150;

	/// <summary>How far a house or a goal must lie beside the way before its side is said (metres): closer, the map's own error decides.</summary>
	private const double Beside = 5;

	/// <summary>A point further from the nearest way is a way off the road: the server leaves the way between them out.</summary>
	private const double OffRoad = 60;

	private readonly TtlCache<WalkPath> _walks = new(TimeSpan.FromHours(1));

	/// <summary>
	/// The request of one walk. Both walking options are needed: without them the server answers a walk that a vehicle
	/// can replace with the vehicle alone.
	/// </summary>
	/// <param name="language">"de" or "en": the words for ways without a name ("service road").</param>
	/// <param name="speed">The share of the normal walking time in percent (125 = a quarter longer).</param>
	/// <param name="noStairs">No stairs; lifts and ramps instead.</param>
	/// <param name="wheelchair">Only what the map calls fit for a wheelchair.</param>
	public static string Query(double fromLatitude, double fromLongitude, double toLatitude, double toLongitude, string language,
		int speed = 100, bool noStairs = false, bool wheelchair = false) =>
		"outputFormat=rapidJSON&coordOutputFormat=WGS84%5Bdd.ddddd%5D&locationServerActive=1"
		+ $"&type_origin=coord&name_origin={Point(fromLatitude, fromLongitude)}"
		+ $"&type_destination=coord&name_destination={Point(toLatitude, toLongitude)}"
		+ "&calcNumberOfTrips=1&itOptionsActive=1&trITMOTvalue100=60"
		+ $"&genC=1&genMaps=0&noElevationProfile=1&noElevationSummary=1&language={language}"
		+ (speed == 100 ? string.Empty : $"&changeSpeed={speed}")
		+ (noStairs || wheelchair ? "&imparedOptionsActive=1" : string.Empty)
		+ (noStairs ? "&noSolidStairs=1" : string.Empty)
		+ (wheelchair ? "&wheelchair=1" : string.Empty);

	/// <summary>
	/// The walk as the passenger wants it (pace, no stairs, step-free); without steps when the server knows none. When there is
	/// none without stairs, the ordinary one answers and says so. A failed request throws.
	/// </summary>
	public async Task<WalkPath> GetAsync(double fromLatitude, double fromLongitude, double toLatitude,
		double toLongitude, string language, RoutingPreferences wishes, CancellationToken cancellationToken = default)
	{
		string query = QueryOf(fromLatitude, fromLongitude, toLatitude, toLongitude, language, wishes);

		return await _walks.GetOrFetchAsync(
			query,
			async () =>
			{
				WalkPath walk = await FetchAsync(query).ConfigureAwait(false);

				if (walk.Steps.Count > 0 || !AvoidsStairs(wishes)) return walk;

				string ordinary = QueryOf(fromLatitude, fromLongitude, toLatitude, toLongitude, language, new() { Pace = wishes.Pace });

				return await FetchAsync(ordinary).ConfigureAwait(false) with { MayHaveStairs = true };
			},
			walk => walk.Steps.Count > 0).ConfigureAwait(false);

		async Task<WalkPath> FetchAsync(string request)
		{
			WalkPath walk = Parse(
				await apiClient.GetAsync($"{InterfaceSchemas.VvoEfaUrl}?{request}", Timeout, cancellationToken).ConfigureAwait(false),
				(fromLatitude, fromLongitude), (toLatitude, toLongitude));

			TimeSpan? duration = IsFar(fromLatitude, fromLongitude, toLatitude, toLongitude) ? walk.Duration * (SpeedOf(wishes) / 50.0) : walk.Duration;

			return walk with { Duration = duration + JourneyFeasibility.WalkTime(walk.MetersOffRoad, wishes.Pace) };
		}
	}

	/// <summary>The way when it was asked for before and is still kept; null when it would have to be fetched.</summary>
	public WalkPath? Kept(double fromLatitude, double fromLongitude, double toLatitude, double toLongitude, string language, RoutingPreferences wishes) =>
		_walks.TryGet(QueryOf(fromLatitude, fromLongitude, toLatitude, toLongitude, language, wishes), out WalkPath way) ? way : null;

	private static string QueryOf(double fromLatitude, double fromLongitude, double toLatitude, double toLongitude, string language, RoutingPreferences wishes) =>
		Query(fromLatitude, fromLongitude, toLatitude, toLongitude, language,
			IsFar(fromLatitude, fromLongitude, toLatitude, toLongitude) ? 50 : SpeedOf(wishes),
			AvoidsStairs(wishes), wishes.Accessibility == AccessibilityNeed.High);

	private static bool IsFar(double fromLatitude, double fromLongitude, double toLatitude, double toLongitude) =>
		GeoMath.DistanceMeters(fromLatitude, fromLongitude, toLatitude, toLongitude) > FarWalk;

	private static int SpeedOf(RoutingPreferences wishes) => (int)Math.Round(JourneyFeasibility.PaceFactor(wishes.Pace) * 100);

	private static bool AvoidsStairs(RoutingPreferences wishes) => wishes.AvoidStairs || wishes.Accessibility != AccessibilityNeed.None;

	/// <summary>
	/// The path of the one journey that is nothing but a footpath, as few steps as one can follow: straight stretches of
	/// one way are one step, and very short pieces (but no stairs, lifts and crossings) are part of their neighbour. A corner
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

		List<(double Latitude, double Longitude)> given =
			[.. (walk?["coords"] as JsonArray ?? []).OfType<JsonArray>().Where(point => point.Count >= 2).Select(point => (Real(point[0]), Real(point[1])))];
		List<Part> parts = [.. WaysOf(walk?["pathDescriptions"] as JsonArray ?? [], given).Select(static part => PartOf(part.Part, part.Way))];
		double offRoad = 0;

		if (given.Count > 1)
		{
			if (from is { } point && AcrossTo(point, given[0]) is { } first) parts.Insert(0, first);
			if (to is { } end && AcrossTo(given[^1], end) is { } last) parts.Add(last);
		}

		List<(double Latitude, double Longitude)> line = [];
		List<Piece> pieces = [];
		int turn = 0;
		int goal = 0;
		string street = string.Empty;

		for (int i = 0; i < parts.Count; i++)
		{
			Part part = parts[i];
			turn = Sum(turn, part.Turn);

			// A turn without a way (between two levels) belongs to the way after it; only a lift leads nowhere on the map.
			if (part.Meters <= 0 && part.Kind != WalkWay.Lift) continue;

			line.AddRange(line.Count > 0 && part.Way.Count > 0 && line[^1] == part.Way[0] ? part.Way.Skip(1) : part.Way);

			// At a right angle to the street one walked along, lights lead across that very street.
			if (part.Kind == WalkWay.Crossing && part.Meters <= LongestOf(WalkWay.Crossing) && Math.Abs(turn) == 90) part = part with { Name = street };

			if (LeadsAcross(parts, i, turn)) part = part with { Kind = WalkWay.Crossing };

			// A footpath may be named after a stop: only a real street is one to cross.
			street = part.Kind == WalkWay.Street && !part.IsFootpath ? part.Name : string.Empty;

			AddPart(pieces, part, turn);
			turn = 0;
		}

		while (pieces.Count > 1)
		{
			// The few metres off a platform are how one leaves it, often across the tracks: they stay a step.
			Piece shortest = pieces.Where((piece, at) => !IsLandmark(piece.Kind) && !(at > 0 && at < pieces.Count - 1 && pieces[at - 1].Kind == WalkWay.Platform && piece.Reach >= WayOffPlatform))
				.OrderBy(piece => piece.Reach).FirstOrDefault();

			if (shortest.Meters == 0 || shortest.Reach >= ShortestStep) break;

			int i = pieces.IndexOf(shortest);

			if (i == pieces.Count - 1)
			{
				// The last few steps are no way of their own, but they lead to the side the goal is on.
				pieces[i - 1] = pieces[i - 1] with { Meters = pieces[i - 1].Meters + shortest.Meters };
				pieces.RemoveAt(i);
				goal = Sum(goal, shortest.Degrees);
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
					Degrees = Sum(shortest.Degrees, next.Degrees), Meters = shortest.Meters + next.Meters, To = next.To,
					Heading = next.Heading ?? shortest.Heading, Into = shortest.Reach < ShortestStep && (i == 0 || shortest.Reach < next.Reach) ? next.Into : shortest.Into, Out = next.Out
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
			[.. pieces.Select(piece => new WalkStep(TurnOf(piece.Degrees), piece.Name, piece.Meters, piece.Kind, piece.Rise))],
			seconds > 0 ? TimeSpan.FromSeconds(seconds) : null,
			pieces.Count > 0 ? pieces[0].SetsOff : null)
		{
			Line = line,
			MetersOffRoad = offRoad,
			OutOfHouse =
				line.Count > 1 && pieces is [{ SetsOff: { } setOff }, ..] && from is { } house && LiesBeside(house, line[0])
					? LeftOrRight(setOff - Bearing(house, line[0])) : null,
			Goal =
				goal != 0 ? LeftOrRight(goal)
					: to is { } door && GeoMath.HeadingAtEnd(line, 10) is { } arriving && LiesBeside(line[^1], door)
						? LeftOrRight(Bearing(line[^1], door) - arriving) : null
		};

		// Nobody knows the way over a field or through a wood: straight ahead is the best guess, for the VVO as well.
		Part? AcrossTo((double Latitude, double Longitude) start, (double Latitude, double Longitude) end)
		{
			double meters = GeoMath.DistanceMeters(start.Latitude, start.Longitude, end.Latitude, end.Longitude);

			if (meters <= OffRoad) return null;

			offRoad += meters;

			return new Part(0, string.Empty, (int)Math.Round(meters), WalkWay.OffRoad, (int)Math.Round(Bearing(start, end) + 360) % 360) { Way = [start, end] };
		}
	}

	private static WalkStart? LeftOrRight(double turn) => WalkPath.SideOf(turn) is var side and (WalkStart.Left or WalkStart.Right) ? side : null;

	/// <summary>Beside the way, not on it and not somewhere else.</summary>
	private static bool LiesBeside((double Latitude, double Longitude) one, (double Latitude, double Longitude) other) =>
		GeoMath.DistanceMeters(one.Latitude, one.Longitude, other.Latitude, other.Longitude) is >= Beside and <= OffRoad;

	private static double Bearing((double Latitude, double Longitude) from, (double Latitude, double Longitude) to) =>
		GeoMath.Bearing(from.Latitude, from.Longitude, to.Latitude, to.Longitude);

	/// <summary>A part of the way as the server gave it, its name cleaned.</summary>
	private readonly record struct Part(int Turn, string Name, int Meters, WalkWay Kind, int? Heading)
	{
		public required List<(double Latitude, double Longitude)> Way { get; init; }
		public bool IsFootpath { get; init; }

		/// <summary>It has a road number: one with traffic.</summary>
		public bool IsMainRoad { get; init; }
		public int Rise { get; init; }
	}

	/// <summary>
	/// Every part with its points. The server counts points it then leaves out of the path (two in the same place), so its
	/// indexes can lead one or two points too far towards the end. Where it left them out, the lengths of the parts tell.
	/// </summary>
	private static IEnumerable<(JsonNode? Part, List<(double Latitude, double Longitude)> Way)> WaysOf(JsonArray parts, List<(double Latitude, double Longitude)> line)
	{
		if (parts.Count == 0 || line.Count == 0) return parts.Select(static part => (part, new List<(double, double)>()));

		double[] along = Along(line);
		int[] ends = [.. parts.Select(static part => Number(part?["toCoordsIndex"]))];
		int surplus = Math.Clamp(ends[^1] - (line.Count - 1), 0, 5);

		// For every number of points left out so far: the ends that fit the lengths best, and by how much they miss them.
		(double Miss, int[] Ends)[] best = [.. Enumerable.Range(0, surplus + 1).Select(static skipped => (skipped == 0 ? 0 : double.PositiveInfinity, Array.Empty<int>()))];

		for (int i = 0; i < ends.Length; i++)
		{
			int meters = Number(parts[i]?["distance"]);

			best =
			[
				.. Enumerable.Range(0, surplus + 1).Select(skipped =>
					best[..(skipped + 1)].Select(before =>
					{
						int start = before.Ends is [.., var last] ? last : 0;
						int end = Math.Clamp(ends[i] - skipped, start, Math.Max(start, line.Count - 1));

						return (Miss: before.Miss + Math.Abs(along[end] - along[start] - meters), Ends: (int[])[.. before.Ends, end]);
					}).MinBy(static way => way.Miss))
			];
		}

		ends = best[^1].Ends;

		return parts.Select((part, i) => (part, (i == 0 ? 0 : ends[i - 1]) is var start && ends[i] > start ? line[start..(ends[i] + 1)] : []));
	}

	private static Part PartOf(JsonNode? part, List<(double Latitude, double Longitude)> way)
	{
		JsonNode? properties = part?["properties"];
		string words = Text(part?["name"]).Trim();
		string kinds = $"{properties?["INDOOR_TYPE"]} {properties?["OUTDOOR_TYPE"]}";
		WalkWay kind = KindOf(kinds, words);
		int meters = Number(part?["distance"]);

		// Round the outline of a platform and back: one walks straight to where it ends.
		if (kind is WalkWay.Platform or WalkWay.Track && meters > 2 * ShortestStep && way.Count > 2
			&& GeoMath.DistanceMeters(way[0].Latitude, way[0].Longitude, way[^1].Latitude, way[^1].Longitude) is var reach && reach < meters / 2.0)
		{
			(meters, way) = ((int)Math.Round(reach), [way[0], way[^1]]);
		}

		// Streets the server takes for a platform.
		if (kind == WalkWay.Platform && meters > LongestPlatform) kind = WalkWay.Street;

		string direction = $"{properties?["FLOOR_LEVEL_CHANGE_DIRECTION"]} {words}";

		return new(DegreesOf(Text(part?["turnDirection"])), kind is WalkWay.Track or WalkWay.Platform ? words.Replace(';', '/') : NameOf(words),
			meters, kind, part?["skyDirection"] is { } sky ? Number(sky) : null)
		{
			Way = way,
			IsMainRoad = words.Split(['/', ';']).Any(static name => RoadNumberRx().IsMatch(name)),
			IsFootpath = kinds.Contains("HIKING_TRAIL", StringComparison.Ordinal),
			Rise = UpRx().IsMatch(direction) ? 1 : DownRx().IsMatch(direction) ? -1 : 0
		};
	}

	/// <summary>
	/// The name one reads on a sign, empty when there is none: no kind of way, no stop, no road number, and one language only
	/// ("Bahnhofsallee - Dwórnišcowa aleja").
	/// </summary>
	private static string NameOf(string words)
	{
		if (words.Length == 0 || char.IsLower(words[0]) || KindOfWayRx().IsMatch(words) || StopRx().IsMatch(words)) return string.Empty;

		return string.Join(" / ",
			words.Split(['/', ';'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
				.Where(static name => !RoadNumberRx().IsMatch(name)).Select(static name => name.Split(" - ")[0]));
	}

	/// <summary>
	/// A few metres on a street that lead across it: off it onto that very street again at a right angle (Adlergasse 6 >
	/// Weißeritzstraße), or over a main road between two other ways. At the end they lead along it to the house.
	/// </summary>
	private static bool LeadsAcross(List<Part> parts, int i, int turn)
	{
		Part part = parts[i];

		if (part is not { Kind: WalkWay.Street, IsFootpath: false, Name.Length: > 0, Meters: <= StreetWidth }) return false;
		if (i == 0 || parts[i - 1].Meters == 0 || i == parts.Count - 1 || parts[i + 1].Name == part.Name) return false;

		return parts[i - 1].Name == part.Name
			? parts[i - 1].Kind == WalkWay.Street && Math.Abs(turn) == 90
			: part.IsMainRoad && turn * parts[i + 1].Turn < 0 && parts.Skip(i + 1).Sum(after => after.Meters) >= ShortestStep;
	}

	/// <summary>
	/// The server calls a whole way after what it begins with: 487 metres over a bridge are "lights", 123 metres with six
	/// metres of stairs "stairs". What it begins with is said, and then the way.
	/// </summary>
	private static void AddPart(List<Piece> pieces, Part part, int turn)
	{
		Piece piece = new(turn, part.Name, part.Meters, part.Kind, part.Heading) { Rise = part.Rise };

		if (part.Meters > LongestOf(part.Kind))
		{
			if (part.Kind == WalkWay.Ramp)
			{
				piece = piece with { Kind = WalkWay.Street };
			}
			else
			{
				double[] along = Along(part.Way);
				int at = Array.FindIndex(along, meters => meters >= ShortestStep / 2.0);
				bool cut = at > 0 && at < along.Length - 1;
				int before = cut ? (int)Math.Round(part.Meters * along[at] / along[^1]) : ShortestStep;

				Add(pieces, piece with { Name = string.Empty, Meters = before }, cut ? part.Way[..(at + 1)] : []);
				Add(pieces, new(0, part.Name, part.Meters - before, WalkWay.Street, null), cut ? part.Way[at..] : []);

				return;
			}
		}

		Add(pieces, piece, part.Way);
	}

	/// <summary>How long stairs, a crossing and so on can be themselves (metres).</summary>
	private static int LongestOf(WalkWay kind) => kind switch
	{
		WalkWay.Crossing => 40,
		WalkWay.Ramp => 40,
		WalkWay.Stairs or WalkWay.Zebra or WalkWay.Rails => 20,
		_ => int.MaxValue
	};

	/// <summary>
	/// A part of the way while the steps are put together: the turn before it in degrees (right is positive) and its
	/// compass direction. Its path, when there is one, begins and ends in the directions <see cref="Into"/> and <see cref="Out"/>.
	/// </summary>
	private readonly record struct Piece(int Degrees, string Name, int Meters, WalkWay Kind, int? Heading)
	{
		public int Rise { get; init; }
		public double? Into { get; init; }
		public double? Out { get; init; }
		public (double Latitude, double Longitude)? From { get; init; }
		public (double Latitude, double Longitude)? To { get; init; }

		/// <summary>The direction it sets off in: the path's own, a short hook at its start aside, else the server's word.</summary>
		public int? SetsOff => Into is { } into && Meters >= ShortestStep ? (int)Math.Round(into + 360) % 360 : Heading;

		/// <summary>How far it leads: a few metres there and back lead nowhere.</summary>
		public double Reach =>
			Meters <= 2 * ShortestStep && From is { } from && To is { } to
				? Math.Min(Meters, GeoMath.DistanceMeters(from.Latitude, from.Longitude, to.Latitude, to.Longitude)) : Meters;
	}

	/// <summary>
	/// The turn one makes, by the path: the server leaves out corners of a few metres, so its words added up said "left"
	/// where the way goes straight on (Kirschenstraße > Espenstraße). Its words count without a path, for a few metres only, and
	/// for the side to which one turns right round.
	/// </summary>
	private static int TurnBetween(Piece before, Piece piece)
	{
		int least = IsLandmark(before.Kind) || IsLandmark(piece.Kind) ? 5 : ShortestStep;

		if (Math.Min(before.Reach, piece.Reach) < least || piece.Into - before.Out is not { } difference) return piece.Degrees;

		double turn = Math.IEEERemainder(difference, 360);

		if (Math.Abs(turn) > 150 && piece.Degrees * turn < 0) turn = -turn;

		return Math.Sign(turn) * Math.Abs(turn) switch { < 22.5 => 0, < 67.5 => 45, < 112.5 => 90, _ => 135 };
	}

	/// <summary>How far to both sides a corner is looked at (metres).</summary>
	private const int Look = 20;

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
			Add(pieces, piece with { Name = piece.Meters - before < Look ? string.Empty : piece.Name, Meters = piece.Meters - before, Degrees = degrees, Heading = heading }, way[at..]);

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

		pieces.Add(pieces.Count > 0 ? piece with { Degrees = TurnBetween(pieces[^1], piece) } : piece);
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
		const double Nearest = 5;

		if (way.Count < 3) return null;

		double[] along = Along(way);

		(int At, double Share, int Degrees, int Heading)? corner = null;
		double sharpest = 60;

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

	/// <summary>Stairs, lifts and crossings: one looks for them, so they stay steps of their own however short.</summary>
	private static bool IsLandmark(WalkWay kind) => kind is WalkWay.Stairs or WalkWay.Lift or WalkWay.Crossing or WalkWay.Zebra or WalkWay.Rails;

	/// <summary>Straight on along the same way (or one without a name) is no step of its own, nor is a footpath's slight bend.</summary>
	private static void JoinStraight(List<Piece> pieces, int i)
	{
		if (i == 0) return;

		(Piece before, Piece piece) = (pieces[i - 1], pieces[i]);
		bool same = (piece.Name, piece.Kind) == (before.Name, before.Kind);

		bool bend =
			same && piece is { Name.Length: 0, Kind: WalkWay.Street } && Math.Abs(piece.Degrees) == 45
			&& Math.Abs(Math.IEEERemainder((piece.Heading - before.Heading) ?? 180, 360)) < 30;

		// Two flights of stairs are one, whichever way the landing turns, and so are two pairs of tracks.
		bool flight = piece.Kind is WalkWay.Stairs or WalkWay.Rails && piece.Kind == before.Kind && piece.Rise == before.Rise;

		// A few metres without a name that go straight on into a street are its beginning.
		bool begins = piece is { Kind: WalkWay.Street, Name.Length: > 0 } && before is { Kind: WalkWay.Street, Name.Length: 0, Meters: < ShortUnnamed };

		// The far half of a wide street, straight on over the next lights, is still the same crossing.
		same |= flight || (piece.Kind == WalkWay.Crossing && before.Kind == WalkWay.Crossing);

		if (piece.Degrees != 0 && !bend && !flight) return;
		if (piece.Kind is WalkWay.Lift or WalkWay.OffRoad || before.Kind == WalkWay.OffRoad) return;

		// A platform ends where it ends.
		if (before.Kind == WalkWay.Platform && !same && piece.Reach >= ShortestStep) return;

		// A passage begins and ends where one sees it; a few metres without a name still belong to it.
		if (!same && !begins
			&& (piece.Name.Length > 0 || (before.Name.Length > 0 && piece.Meters >= LongUnnamed) || IsLandmark(piece.Kind) || IsLandmark(before.Kind) || piece.Kind == WalkWay.Passage
				|| (before.Kind == WalkWay.Passage && piece.Meters >= ShortestStep))) return;

		pieces[i - 1] = before with
		{
			Name = before.Name.Length > 0 ? before.Name : same || begins ? piece.Name : string.Empty,
			Meters = before.Meters + piece.Meters, To = piece.To,
			Into = before.Reach < ShortestStep && before.Reach < piece.Reach ? piece.Into : before.Into,
			Out = piece.Reach < ShortestStep && piece.Reach < before.Reach ? before.Out : piece.Out
		};
		pieces.RemoveAt(i);
	}

	/// <param name="kinds">Indoors and outdoors, each one word or a list of them: ["HIKING_TRAIL","TRAFFICLIGHT"].</param>
	private static WalkWay KindOf(string kinds, string name)
	{
		return Is("LIFT") ? WalkWay.Lift
			: Is("STAIRS") || StairsRx().IsMatch(name) ? WalkWay.Stairs
			: Is("TRAFFICLIGHT") ? WalkWay.Crossing
			: Is("ZEBRA_CROSSING") ? WalkWay.Zebra
			: Is("RAILCROSSING") ? WalkWay.Rails
			: Is("RAMP") ? WalkWay.Ramp
			: Is("BUILDING_WAY") ? WalkWay.Passage
			: name is "Wirtschaftsweg" or "service road" ? WalkWay.Access
			: TrackRx().IsMatch(name) ? WalkWay.Track
			: Is("PLATFORM_WAY") ? WalkWay.Platform
			: WalkWay.Street;

		bool Is(string kind) => kinds.Contains(kind, StringComparison.Ordinal);
	}

	/// <summary>Two turns in one; right round keeps the side it was made to.</summary>
	private static int Sum(int one, int other) => one + other is var sum && sum > 225 ? sum - 360 : sum < -225 ? sum + 360 : sum;

	private static int DegreesOf(string direction) =>
		direction switch
		{
			"SHARP_LEFT" => -135,
			"LEFT" => -90,
			"SLIGHT_LEFT" => -45,
			"SLIGHT_RIGHT" => 45,
			"RIGHT" => 90,
			"SHARP_RIGHT" => 135,
			"U_TURN" => 180,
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
	[GeneratedRegex(@"^[ABSK] ?\d+$")]
	private static partial Regex RoadNumberRx();

	/// <summary>The kinds of way the server puts where the map has no name; in English they begin with a small letter.</summary>
	[GeneratedRegex("^(Fußweg|Fußgängerzone|Fußgängerampel|Zebrastreifen|Gleisquerung|(Außen)?(treppe|rampe)|(Innerorts?|Lokal|Regional|Anlieger|Fern)straße|Wirtschaftsweg|Radweg|(Treppe|Rampe|Aufzug|Rolltreppe) (auf|ab)wärts .*)$", RegexOptions.IgnoreCase)]
	private static partial Regex KindOfWayRx();

	/// <summary>A stop, not a street: "Saarstraße/74", "Freital, Sachsenplatz", "Zoo (Haupteingang)", "Bahnhof Mitte / Könneritzstraße".</summary>
	[GeneratedRegex(@"[,(]| / |/\s*\d+$|^(Bf\.|Bahnsteig)")]
	private static partial Regex StopRx();

	/// <summary>"2", "1;2".</summary>
	[GeneratedRegex(@"^\d{1,2}[a-z]?(;\d{1,2}[a-z]?)*$")]
	private static partial Regex TrackRx();

	[GeneratedRegex("^(Treppe|stairs)", RegexOptions.IgnoreCase)]
	private static partial Regex StairsRx();

	[GeneratedRegex(@"\bUP\b|aufwärts|\bup(ward)?s?\b")]
	private static partial Regex UpRx();

	[GeneratedRegex(@"\bDOWN\b|abwärts|\bdown(ward)?s?\b")]
	private static partial Regex DownRx();
}
