using DDjourneys.Core.Models;
using DDjourneys.Core.Services;

namespace DDjourneys.Tracking.Tests;

/// <summary>Reading the footpath of an EFA answer (shape as answered by efa.vvo-online.de on 2026-12-24).</summary>
public sealed class WalkDirectionsTests
{
	private const string Json =
		"""
		{"journeys":[
		 {"legs":[{"transportation":{"product":{"class":4}}},{"transportation":{"product":{"class":100}},"pathDescriptions":[{"turnDirection":"LEFT","name":"wrong","distance":5}]}]},
		 {"legs":[{"duration":120,"transportation":{"product":{"class":100}},"pathDescriptions":[
		  {"turnDirection":"UNKNOWN","manoeuvre":"ORIGIN","name":"","distance":0},
		  {"turnDirection":"STRAIGHT","manoeuvre":"KEEP","name":"","distance":44},
		  {"turnDirection":"RIGHT","manoeuvre":"TURN","name":"Dölzschener Straße/K 6276","distance":51},
		  {"turnDirection":"STRAIGHT","manoeuvre":"KEEP","name":"Dölzschener Straße","distance":20},
		  {"turnDirection":"STRAIGHT","manoeuvre":"CONTINUE","name":"","distance":9},
		  {"turnDirection":"SHARP_LEFT","manoeuvre":"TURN","name":"","distance":12}]}]}]}
		""";

	[Fact]
	public void The_footpath_only_journey_is_read_and_straight_stretches_are_one_step()
	{
		WalkPath walk = WalkDirections.Parse(Json);

		// The last 12 metres are too short for a step of their own.
		Assert.Equal([new WalkStep(WalkTurn.Straight, "", 44), new WalkStep(WalkTurn.Right, "Dölzschener Straße", 92)], walk.Steps);
		Assert.Equal((136, TimeSpan.FromSeconds(120)), (walk.Meters, walk.Duration));
	}

	/// <summary>Left and right again within a few metres is straight on; the longer part gives the name.</summary>
	[Fact]
	public void A_short_piece_belongs_to_the_step_after_it() =>
		Assert.Equal(
			[new WalkStep(WalkTurn.Straight, "A", 40), new WalkStep(WalkTurn.Straight, "B", 53), new WalkStep(WalkTurn.SharpRight, "C", 34)],
			Walk(("STRAIGHT", "A", 40), ("LEFT", "", 3), ("RIGHT", "B", 50), ("RIGHT", "", 4), ("SLIGHT_RIGHT", "C", 30)).Steps);

	[Fact]
	public void A_long_way_has_eight_steps_at_most_and_loses_no_metre()
	{
		WalkPath walk = Walk([.. Enumerable.Range(0, 20).Select(i => ("LEFT", $"Way {i}", 20 + i))]);

		Assert.Equal(8, walk.Steps.Count);
		Assert.Equal(590, walk.Meters);
	}

	/// <summary>Hauptbahnhof, tram platform 3 to track 13: stairs stay steps of their own however short, tracks are told from streets.</summary>
	[Fact]
	public void Stairs_and_tracks_are_kept_apart()
	{
		WalkPath walk = WalkDirections.Parse(
			"""
			{"journeys":[{"legs":[{"duration":420,"transportation":{"product":{"class":100}},"pathDescriptions":[
			 {"turnDirection":"UNKNOWN","name":"Hauptbahnhof/3","distance":0},
			 {"turnDirection":"LEFT","name":"12","distance":208,"properties":{"INDOOR_TYPE":"PLATFORM_WAY"}},
			 {"turnDirection":"SLIGHT_RIGHT","name":"Treppe abwärts zur Ebene 0","distance":11,"properties":{"INDOOR_TYPE":"STAIRS"}},
			 {"turnDirection":"SHARP_LEFT","name":"","distance":0},
			 {"turnDirection":"SLIGHT_RIGHT","name":"","distance":31,"properties":{"INDOOR_TYPE":"BUILDING_WAY"}},
			 {"turnDirection":"STRAIGHT","name":"Treppe aufwärts zur Ebene 1","distance":17,"properties":{"INDOOR_TYPE":"STAIRS"}},
			 {"turnDirection":"STRAIGHT","name":"13","distance":54,"properties":{"INDOOR_TYPE":"PLATFORM_WAY"}}]}]}]}
			""");

		Assert.Equal(
			[
				new WalkStep(WalkTurn.Left, "12", 208, WalkWay.Track),
				new WalkStep(WalkTurn.SlightRight, "Treppe abwärts zur Ebene 0", 11, WalkWay.Stairs),
				new WalkStep(WalkTurn.Left, "", 31, WalkWay.Passage),
				new WalkStep(WalkTurn.Straight, "Treppe aufwärts zur Ebene 1", 17, WalkWay.Stairs),
				new WalkStep(WalkTurn.Straight, "13", 54, WalkWay.Track)],
			walk.Steps);
	}

	/// <summary>Kirschenstraße to Altgorbitzer Ring 30 as answered: twelve parts, five steps.</summary>
	[Fact]
	public void A_winding_way_becomes_steps_one_can_follow()
	{
		WalkPath walk = Walk(
			("STRAIGHT", "Kirschenstraße", 57), ("RIGHT", "", 10), ("LEFT", "", 43), ("LEFT", "", 14), ("RIGHT", "", 3),
			("LEFT", "Espenstraße", 193), ("RIGHT", "Altgorbitzer Ring", 7), ("LEFT", "", 4), ("LEFT", "", 7),
			("SHARP_RIGHT", "", 35), ("SLIGHT_LEFT", "Wirtschaftsweg", 70), ("LEFT", "Außenrampe", 8));

		Assert.Equal(
			[
				new WalkStep(WalkTurn.Straight, "Kirschenstraße", 110), new WalkStep(WalkTurn.Left, "Espenstraße", 210),
				new WalkStep(WalkTurn.Left, "Altgorbitzer Ring", 18), new WalkStep(WalkTurn.SharpRight, "", 35),
				new WalkStep(WalkTurn.SlightLeft, "Wirtschaftsweg", 78, WalkWay.Access)],
			walk.Steps);
		Assert.Equal(WalkStart.Left, walk.Goal);
	}

	/// <summary>
	/// Kirschenstraße, tram 7 to Espenstraße as answered: the first part is the platform, named after the stop, and runs
	/// against the direction the tram came in. A crossing with lights has two kinds at once.
	/// </summary>
	[Fact]
	public void The_first_step_is_told_from_the_vehicle_and_a_platform_is_no_street()
	{
		WalkPath walk = WalkDirections.Parse(
			"""
			{"journeys":[{"legs":[{"duration":200,"transportation":{"product":{"class":100}},"pathDescriptions":[
			 {"turnDirection":"UNKNOWN","name":"","distance":0,"skyDirection":0},
			 {"turnDirection":"STRAIGHT","name":"Kirschenstraße","distance":57,"skyDirection":171,"properties":{"INDOOR_TYPE":"PLATFORM_WAY"}},
			 {"turnDirection":"LEFT","name":"","distance":20,"skyDirection":80,"properties":{"OUTDOOR_TYPE":["HIKING_TRAIL","TRAFFICLIGHT"]}},
			 {"turnDirection":"RIGHT","name":"Kirschenstraße","distance":40,"skyDirection":170}]}]}]}
			""");

		Assert.Equal(
			[
				new WalkStep(WalkTurn.Straight, "Kirschenstraße", 57, WalkWay.Platform), new WalkStep(WalkTurn.Left, "", 20, WalkWay.Crossing),
				new WalkStep(WalkTurn.Right, "Kirschenstraße", 40)],
			walk.Steps);

		double? travel = GeoMath.HeadingAtEnd([(51.045658, 13.663787), (51.046164, 13.663606)]);

		Assert.InRange(travel!.Value, 344, 350);
		Assert.Equal(WalkStart.Back, walk.StartFrom(travel));
		Assert.Null(walk.StartFrom(null));
	}

	/// <summary>
	/// Kapellenweg to Altgorbitzer Ring 30 as answered with its path (2026-12-25): the 90 metres named nothing lead 18
	/// metres back along the platform and then left, which the server does not say. The door is up a ramp on the right.
	/// </summary>
	[Fact]
	public void A_corner_inside_a_piece_is_a_turn()
	{
		WalkPath walk = WalkDirections.Parse(
			"""
			{"journeys":[{"legs":[{"duration":341,"transportation":{"product":{"class":100}},"coords":[
			 [51.040066,13.666043],[51.040066,13.666115],[51.040077,13.666115],[51.040077,13.666286],[51.040077,13.666331],[51.040094,13.666367],[51.040123,13.666394],[51.040156,13.666412],[51.040642,13.666412],[51.040738,13.666412],[51.040738,13.666493],[51.040885,13.666493],[51.040947,13.666493],[51.040987,13.666493],[51.041128,13.666448],[51.041258,13.666394],[51.041337,13.666349],[51.04141,13.666295],[51.042043,13.665522],[51.042088,13.665478],[51.042201,13.665397],[51.042308,13.665352],[51.042421,13.665316],[51.04245,13.665549],[51.042563,13.665522],[51.042687,13.665487],[51.042817,13.66546],[51.042822,13.665495],[51.042822,13.665513],[51.042828,13.665576]],"pathDescriptions":[
			 {"turnDirection":"UNKNOWN","name":"Kapellenweg","distance":0,"fromCoordsIndex":0,"toCoordsIndex":0},
			 {"turnDirection":"STRAIGHT","name":"Kapellenweg","distance":5,"skyDirection":97,"fromCoordsIndex":0,"toCoordsIndex":1},
			 {"turnDirection":"LEFT","name":"","distance":1,"skyDirection":0,"fromCoordsIndex":1,"toCoordsIndex":2,"properties":{"OUTDOOR_TYPE":"HIKING_TRAIL"}},
			 {"turnDirection":"RIGHT","name":"","distance":90,"skyDirection":91,"fromCoordsIndex":2,"toCoordsIndex":9,"properties":{"OUTDOOR_TYPE":"HIKING_TRAIL"}},
			 {"turnDirection":"RIGHT","name":"","distance":5,"skyDirection":90,"fromCoordsIndex":9,"toCoordsIndex":10,"properties":{"OUTDOOR_TYPE":"HIKING_TRAIL"}},
			 {"turnDirection":"LEFT","name":"Altgorbitzer Ring","distance":210,"skyDirection":359,"fromCoordsIndex":10,"toCoordsIndex":22},
			 {"turnDirection":"RIGHT","name":"Wirtschaftsweg","distance":16,"skyDirection":80,"fromCoordsIndex":22,"toCoordsIndex":23},
			 {"turnDirection":"LEFT","name":"Wirtschaftsweg","distance":41,"skyDirection":350,"fromCoordsIndex":23,"toCoordsIndex":26},
			 {"turnDirection":"RIGHT","name":"Außenrampe","distance":8,"skyDirection":80,"fromCoordsIndex":26,"toCoordsIndex":29,"properties":{"OUTDOOR_TYPE":"OUTDOOR_RAMP"}}]}]}]}
			""");

		Assert.Equal(
			[(WalkTurn.Left, ""), (WalkTurn.Straight, "Altgorbitzer Ring"), (WalkTurn.Right, "Wirtschaftsweg"), (WalkTurn.Left, "Wirtschaftsweg")],
			walk.Steps.Skip(1).Select(step => (step.Turn, step.Name)));
		Assert.InRange(walk.Steps[0].Meters, 20, 30);
		Assert.Equal((376, 30, WalkStart.Right, WalkStart.Back), (walk.Meters, walk.Line.Count, walk.Goal, walk.StartFrom(271.8)));
	}

	/// <summary>
	/// Adlergasse 6 to Bahnhof Mitte as answered (2026-12-25): lights are steps of their own and name the street they lead
	/// across, the passage through the station is told from them, and the house stands north-west of its street.
	/// </summary>
	[Fact]
	public void Crossings_and_passages_are_steps_of_their_own()
	{
		WalkPath walk = WalkDirections.Parse(
			"""
			{"journeys":[{"legs":[{"duration":374,"transportation":{"product":{"class":100}},"coords":[[51.05609,13.72145],[51.05579,13.72097]],"pathDescriptions":[
			 {"turnDirection":"STRAIGHT","name":"Adlergasse","distance":47,"skyDirection":225,"fromCoordsIndex":0,"toCoordsIndex":1},
			 {"turnDirection":"LEFT","name":"Wachsbleichstraße","distance":43,"skyDirection":114},
			 {"turnDirection":"LEFT","name":"Weißeritzstraße","distance":85,"skyDirection":45},
			 {"turnDirection":"RIGHT","name":"Fußgängerampel","distance":23,"skyDirection":137,"properties":{"OUTDOOR_TYPE":"TRAFFICLIGHT"}},
			 {"turnDirection":"STRAIGHT","name":"","distance":1,"skyDirection":137,"properties":{"OUTDOOR_TYPE":"HIKING_TRAIL"}},
			 {"turnDirection":"LEFT","name":"","distance":7,"skyDirection":47,"properties":{"OUTDOOR_TYPE":"HIKING_TRAIL"}},
			 {"turnDirection":"RIGHT","name":"","distance":47,"skyDirection":131,"properties":{"OUTDOOR_TYPE":"HIKING_TRAIL"}},
			 {"turnDirection":"STRAIGHT","name":"","distance":46,"skyDirection":129,"properties":{"INDOOR_TYPE":"BUILDING_WAY"}},
			 {"turnDirection":"STRAIGHT","name":"","distance":5,"skyDirection":134,"properties":{"OUTDOOR_TYPE":"HIKING_TRAIL"}},
			 {"turnDirection":"RIGHT","name":"Könneritzstraße/B 173","distance":9,"skyDirection":220},
			 {"turnDirection":"LEFT","name":"Fußgängerampel","distance":3,"skyDirection":130,"properties":{"OUTDOOR_TYPE":"TRAFFICLIGHT"}},
			 {"turnDirection":"LEFT","name":"Bahnhof Mitte / Könneritzstraße","distance":8,"skyDirection":48,"properties":{"INDOOR_TYPE":"PLATFORM_WAY"}}]}]}]}
			""",
			from: (51.05614, 13.72138));

		Assert.Equal(
			[
				new WalkStep(WalkTurn.Straight, "Adlergasse", 47), new WalkStep(WalkTurn.Left, "Wachsbleichstraße", 43),
				new WalkStep(WalkTurn.Left, "Weißeritzstraße", 85), new WalkStep(WalkTurn.Right, "Weißeritzstraße", 23, WalkWay.Crossing),
				new WalkStep(WalkTurn.Straight, "", 55), new WalkStep(WalkTurn.Straight, "", 51, WalkWay.Passage),
				new WalkStep(WalkTurn.Straight, "Könneritzstraße", 20, WalkWay.Crossing)],
			walk.Steps);
		Assert.Equal((WalkStart.Right, WalkStart.Left), (walk.OutOfHouse, walk.Goal));
	}

	/// <summary>S-Bf. Freiberger Straße, platform 3 to 2 as answered: right across the tracks, then left; a footpath's slight bend is none.</summary>
	[Theory]
	[InlineData("Fußgängerampel", "Fußweg", "Fußweg")]
	[InlineData("traffic light", "shared-use path", "sidewalk")]
	public void A_short_crossing_keeps_its_turn(string light, string path, string sidewalk)
	{
		WalkPath walk = WalkDirections.Parse(
			$$$"""
			{"journeys":[{"legs":[{"duration":281,"transportation":{"product":{"class":100}},"pathDescriptions":[
			 {"turnDirection":"STRAIGHT","name":"S-Bahnhof Freiberger Straße","distance":38,"skyDirection":342,"properties":{"OUTDOOR_TYPE":"HIKING_TRAIL"}},
			 {"turnDirection":"RIGHT","name":"{{{light}}}","distance":8,"skyDirection":72,"properties":{"OUTDOOR_TYPE":"TRAFFICLIGHT"}},
			 {"turnDirection":"LEFT","name":"","distance":22,"skyDirection":3,"properties":{"OUTDOOR_TYPE":"HIKING_TRAIL"}},
			 {"turnDirection":"SLIGHT_LEFT","name":"{{{path}}}","distance":18,"skyDirection":344},
			 {"turnDirection":"RIGHT","name":"{{{light}}}","distance":26,"skyDirection":75,"properties":{"OUTDOOR_TYPE":"TRAFFICLIGHT"}},
			 {"turnDirection":"SLIGHT_LEFT","name":"{{{sidewalk}}}","distance":7,"skyDirection":359},
			 {"turnDirection":"SLIGHT_LEFT","name":"{{{light}}}","distance":17,"skyDirection":342,"properties":{"OUTDOOR_TYPE":"TRAFFICLIGHT"}},
			 {"turnDirection":"RIGHT","name":"S-Bahnhof Freiberger Straße","distance":19,"skyDirection":72,"properties":{"OUTDOOR_TYPE":"HIKING_TRAIL","INDOOR_TYPE":"PLATFORM_WAY"}}]}]}]}
			""");

		Assert.Equal(
			[
				(WalkTurn.Straight, 38, WalkWay.Street), (WalkTurn.Right, 8, WalkWay.Crossing), (WalkTurn.Left, 40, WalkWay.Street),
				(WalkTurn.Right, 26, WalkWay.Crossing), (WalkTurn.Left, 24, WalkWay.Crossing), (WalkTurn.Right, 19, WalkWay.Platform)],
			walk.Steps.Select(step => (step.Turn, step.Meters, step.Way)));
		Assert.All(walk.Steps.Where(step => step.Way == WalkWay.Crossing), step => Assert.Empty(step.Name));
	}

	[Theory]
	[InlineData(350, 10, WalkStart.Ahead)]
	[InlineData(90, 0, WalkStart.Right)]
	[InlineData(0, 90, WalkStart.Left)]
	[InlineData(10, 200, WalkStart.Back)]
	public void The_start_is_seen_in_the_direction_of_travel(int heading, double travel, WalkStart start) =>
		Assert.Equal(start, new WalkPath([], null, heading).StartFrom(travel));

	[Theory]
	[InlineData("Pennricher Straße", "Pennricher Straße", true)]
	[InlineData("S-Bahnhof Freiberger Straße", "Freiberger Straße", true)]
	[InlineData("S-Bahnhof Freiberger Straße", "S-Bf. Freiberger Straße", true)]
	[InlineData("Mittelstraße", "Bahnhof Mitte", false)]
	[InlineData("Am Bahnhof", "Bahnhof", false)]
	[InlineData("Pennricher Straße", "Dresden Pennricher Straße", true)]
	[InlineData("Rudolf-Renner-Straße", "Pennricher Straße", false)]
	[InlineData("", "Pennricher Straße", false)]
	[InlineData("Pennricher Straße", null, false)]
	public void A_way_named_like_the_stop_is_recognised(string way, string? stop, bool named) =>
		Assert.Equal(named, new WalkStep(WalkTurn.Straight, way, 85).IsNamedLike(stop));

	/// <summary>A point or a few metres are no direction.</summary>
	[Fact]
	public void A_way_too_short_has_no_heading()
	{
		Assert.Null(GeoMath.HeadingAtEnd([(51.0, 13.7)]));
		Assert.Null(GeoMath.HeadingAtEnd([(51.0, 13.7), (51.0001, 13.7)]));
	}

	/// <summary>
	/// Adlergasse 6 > Weißeritzstraße (live, 2026-12-26): along Friedrichstraße, then "left, Friedrichstraße, 15 m" to the
	/// platform on the far side. Turning onto the street one walks along is crossing it, not a second Friedrichstraße.
	/// </summary>
	[Fact]
	public void Turning_onto_the_same_street_for_a_few_metres_crosses_it()
	{
		const string Answer = """
			{"journeys":[{"legs":[{"duration":261,"transportation":{"product":{"class":100}},"coords":[[51.056099,13.721452],[51.056093,13.721443],[51.056342,13.721829],[51.056472,13.722026],[51.056652,13.722323],[51.056658,13.722305],[51.056715,13.72235],[51.056816,13.72244],[51.056861,13.722485],[51.057008,13.72261],[51.057183,13.722754],[51.05733,13.722862],[51.057353,13.722871],[51.057663,13.722997],[51.057782,13.723104],[51.058098,13.723365],[51.058166,13.723446],[51.058183,13.723455],[51.058183,13.723446],[51.058239,13.723284],[51.058245,13.723284],[51.058245,13.723293]],"pathDescriptions":[{"turnDirection":"UNKNOWN","name":"Adlergasse","distance":0,"fromCoordsIndex":0,"toCoordsIndex":1},{"turnDirection":"STRAIGHT","name":"Adlergasse","skyDirection":45,"distance":86,"fromCoordsIndex":1,"toCoordsIndex":4,"properties":{"TRACK_ILLUMINATED":"true"}},{"turnDirection":"LEFT","name":"Seminarstraße","skyDirection":296,"distance":1,"fromCoordsIndex":4,"toCoordsIndex":5,"properties":{"TRACK_ILLUMINATED":"true"}},{"turnDirection":"STRAIGHT","name":"Friedrichstraße","skyDirection":26,"distance":186,"fromCoordsIndex":5,"toCoordsIndex":16,"properties":{"OUTDOOR_TYPE":"HIKING_TRAIL","TRACK_ILLUMINATED":"true"}},{"turnDirection":"LEFT","name":"Friedrichstraße","skyDirection":307,"distance":15,"fromCoordsIndex":16,"toCoordsIndex":19,"properties":{"TRACK_ILLUMINATED":"true"}},{"turnDirection":"RIGHT","name":"Wirtschaftsweg","skyDirection":33,"distance":1,"fromCoordsIndex":19,"toCoordsIndex":21}]}]}]}
			""";

		WalkPath path = WalkDirections.Parse(Answer, (51.05614, 13.72138), (51.05825, 13.72328));

		Assert.Equal(
			[(WalkTurn.Straight, WalkWay.Street, "Adlergasse"), (WalkTurn.Left, WalkWay.Street, "Friedrichstraße"), (WalkTurn.Left, WalkWay.Crossing, "Friedrichstraße")],
			path.Steps.Select(step => (step.Turn, step.Way, step.Name)));
		Assert.Equal(289, path.Steps.Sum(step => step.Meters));
		Assert.Equal(WalkStart.Right, path.Goal);
	}

	private static WalkPath Walk(params (string Turn, string Name, int Meters)[] parts)
	{
		string steps = string.Join(",", parts.Select(part =>
			$$"""{"turnDirection":"{{part.Turn}}","name":"{{part.Name}}","distance":{{part.Meters}} }"""));

		return WalkDirections.Parse(
			$$$"""{"journeys":[{"legs":[{"transportation":{"product":{"class":100}},"pathDescriptions":[{{{steps}}}]}]}]}""");
	}

	[Theory]
	[InlineData("not json")]
	[InlineData("{}")]
	[InlineData("{\"journeys\":[]}")]
	[InlineData("{\"journeys\":[{\"legs\":[{\"transportation\":{\"product\":{\"class\":4}}}]}]}")]
	public void An_answer_without_a_footpath_has_no_steps(string json) => Assert.Empty(WalkDirections.Parse(json).Steps);

	/// <summary>The pace as a share of the normal time, the app's own factor; the normal pace is the server's default.</summary>
	[Theory]
	[InlineData(WalkingPace.Slow, "&changeSpeed=125")]
	[InlineData(WalkingPace.VeryFast, "&changeSpeed=64")]
	[InlineData(WalkingPace.Normal, "&language=de")]
	public void The_request_carries_the_pace(WalkingPace pace, string end) =>
		Assert.EndsWith(end, WalkDirections.Query(51.03, 13.698, 51.04, 13.7, "de", pace), StringComparison.Ordinal);

	[Fact]
	public void The_request_carries_longitude_first_and_asks_for_the_walk() =>
		Assert.Contains(
			"name_origin=13.69800:51.03000:WGS84%5Bdd.ddddd%5D&type_destination=coord&name_destination=13.70000:51.04000:WGS84%5Bdd.ddddd%5D&calcNumberOfTrips=1&itOptionsActive=1&trITMOTvalue100=60",
			WalkDirections.Query(51.03, 13.698, 51.04, 13.7, "de"), StringComparison.Ordinal);
}
