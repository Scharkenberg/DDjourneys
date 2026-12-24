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
				new WalkStep(WalkTurn.Left, "", 31),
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
				new WalkStep(WalkTurn.SlightLeft, "Wirtschaftsweg", 78)],
			walk.Steps);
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

	[Fact]
	public void The_request_carries_longitude_first_and_asks_for_the_walk() =>
		Assert.Contains(
			"name_origin=13.69800:51.03000:WGS84%5Bdd.ddddd%5D&type_destination=coord&name_destination=13.70000:51.04000:WGS84%5Bdd.ddddd%5D&calcNumberOfTrips=1&itOptionsActive=1&trITMOTvalue100=60",
			WalkDirections.Query(51.03, 13.698, 51.04, 13.7, "de"), StringComparison.Ordinal);
}
