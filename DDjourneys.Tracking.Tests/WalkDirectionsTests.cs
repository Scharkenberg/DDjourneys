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

	private static WalkPath Walk(params (string Turn, string Name, int Meters)[] parts) =>
		WalkDirections.Parse(
			$$"""{"journeys":[{"legs":[{"transportation":{"product":{"class":100}},"pathDescriptions":[{{string.Join(",",
				parts.Select(part => $$"""{"turnDirection":"{{part.Turn}}","name":"{{part.Name}}","distance":{{part.Meters}}}"""))}}]}]}]}""");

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
