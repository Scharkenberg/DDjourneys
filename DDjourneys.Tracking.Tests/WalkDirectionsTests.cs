using DDjourneys.Core.Services;

namespace DDjourneys.Tracking.Tests;

/// <summary>Reading the footpath of an EFA answer (shape as answered by efa.vvo-online.de on 2026-12-24).</summary>
public sealed class WalkDirectionsTests
{
	private const string Json =
		"""
		{"journeys":[
		 {"legs":[{"transportation":{"product":{"class":4}}},{"transportation":{"product":{"class":100}},"pathDescriptions":[{"turnDirection":"LEFT","name":"wrong","distance":5}]}]},
		 {"legs":[{"transportation":{"product":{"class":100}},"pathDescriptions":[
		  {"turnDirection":"UNKNOWN","manoeuvre":"ORIGIN","name":"","distance":0},
		  {"turnDirection":"STRAIGHT","manoeuvre":"KEEP","name":"","distance":44},
		  {"turnDirection":"RIGHT","manoeuvre":"TURN","name":"Dölzschener Straße/K 6276","distance":51},
		  {"turnDirection":"STRAIGHT","manoeuvre":"KEEP","name":"Dölzschener Straße","distance":20},
		  {"turnDirection":"STRAIGHT","manoeuvre":"CONTINUE","name":"","distance":9},
		  {"turnDirection":"SHARP_LEFT","manoeuvre":"TURN","name":"","distance":12}]}]}]}
		""";

	[Fact]
	public void The_footpath_only_journey_is_read_and_straight_stretches_are_one_step() =>
		Assert.Equal(
			[
				new WalkStep(WalkTurn.Straight, "", 44),
				new WalkStep(WalkTurn.Right, "Dölzschener Straße", 80),
				new WalkStep(WalkTurn.SharpLeft, "", 12)],
			WalkDirections.Parse(Json));

	[Theory]
	[InlineData("not json")]
	[InlineData("{}")]
	[InlineData("{\"journeys\":[]}")]
	[InlineData("{\"journeys\":[{\"legs\":[{\"transportation\":{\"product\":{\"class\":4}}}]}]}")]
	public void An_answer_without_a_footpath_has_no_steps(string json) => Assert.Empty(WalkDirections.Parse(json));

	[Fact]
	public void The_request_carries_longitude_first_and_asks_for_the_walk() =>
		Assert.Contains(
			"name_origin=13.69800:51.03000:WGS84%5Bdd.ddddd%5D&type_destination=coord&name_destination=13.70000:51.04000:WGS84%5Bdd.ddddd%5D&calcNumberOfTrips=1&itOptionsActive=1&trITMOTvalue100=60",
			WalkDirections.Query(51.03, 13.698, 51.04, 13.7, "de"), StringComparison.Ordinal);
}
