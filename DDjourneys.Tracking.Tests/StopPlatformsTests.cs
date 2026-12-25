using DDjourneys.Core.Services;

namespace DDjourneys.Tracking.Tests;

/// <summary>Answers of the VVO's server from 25 December 2026, cut down to what is read.</summary>
public sealed class StopPlatformsTests
{
	private static string Point(string id, string stop, string sign, double latitude, double longitude, string characteristics = "Bstg.") =>
		FormattableString.Invariant($$$"""
			{"id":"{{{id}}}","type":"platform","coord":[{{{latitude}}},{{{longitude}}}],
			 "properties":{"STOP_GLOBAL_ID":"{{{stop}}}","IDENTIFIER":"{{{sign}}}","STOP_POINT_CHARACTERISTICS":"{{{characteristics}}}"}}
			""");

	private static string Answer(params string[] points) => $$"""{"version":"10.6","locations":[{{string.Join(',', points)}}]}""";

	private static readonly string Altcotta = Answer(
		Point("de:14612:176:1:2", "de:14612:176", "2", 51.05646, 13.688034),
		Point("de:14612:176:1:1", "de:14612:176", "1", 51.056585, 13.687621),
		Point("de:14612:176:9:91", "de:14612:176", "91", 51.056026, 13.687882, ""),
		Point("de:14612:176:2:3", "de:14612:176", "3", 51.056912, 13.687468),
		Point("de:14612:176:9:93", "de:14612:176", "93", 51.057494, 13.686103, ""),
		Point("de:14612:176:3:4", "de:14612:176", "4", 51.057415, 13.6871));

	[Theory]
	[InlineData("de:14612:176")]
	[InlineData("33000176")]
	public void The_platforms_are_named_as_on_their_signs(string stopId)
	{
		IReadOnlyList<StopPlatform> platforms = StopPlatforms.Parse(Altcotta, stopId, 51.0567, 13.6876);

		Assert.Equal(["1", "2", "3", "4", "91", "93"], platforms.Select(platform => platform.Number));
		Assert.Equal(51.056585, platforms[0].Latitude);
		Assert.Equal([StopPlatformKind.Platform, StopPlatformKind.Replacement], platforms.Select(platform => platform.Kind).Distinct());
	}

	[Fact]
	public void A_track_has_the_number_people_know_and_two_at_one_island_are_one()
	{
		string answer = Answer(
			Point("de:14612:28:10:Gleis3", "de:14612:28", "Gl. 3", 51.04001, 13.73153, "Gleis"),
			Point("de:14612:28:10:Gleis4", "de:14612:28", "Gl. 4", 51.03934, 13.73440, "Gleis"),
			Point("de:14612:28:12:Gleis14", "de:14612:28", "Gl.11", 51.04052, 13.73196, "Gleis"),
			Point("de:14612:28:12:Gleis13", "de:14612:28", "Gl.10", 51.04045, 13.731899, "Gleis"));

		IReadOnlyList<StopPlatform> tracks = StopPlatforms.Parse(answer, "33000028", 51.0400, 13.7325);

		Assert.Equal(["3", "4", "10/11"], tracks.Select(track => track.Number));
		Assert.All(tracks, track => Assert.Equal(StopPlatformKind.Track, track.Kind));
	}

	[Fact]
	public void The_pier_on_the_other_bank_is_another_stop()
	{
		string answer = Answer(
			Point("de:14612:408:0:Faehre", "de:14612:408", "51", 51.061864, 13.766412, ""),
			Point("de:14612:409:0:Faehre", "de:14612:409", "52", 51.062682, 13.765604, ""));

		StopPlatform pier = Assert.Single(StopPlatforms.Parse(answer, "de:14612:409", 51.061864, 13.766412));

		Assert.Equal((StopPlatformKind.Pier, "", 51.062682), (pier.Kind, pier.Number, pier.Latitude));

		// A stop known by another id is the one standing there; one too far away is not guessed.
		Assert.Equal("de:14612:408:0:Faehre", Assert.Single(StopPlatforms.Parse(answer, "x", 51.0618, 13.7664)).Id);
		Assert.Empty(StopPlatforms.Parse(answer, "x", 51.0600, 13.7664));
	}

	[Theory]
	[InlineData("")]
	[InlineData("<html>")]
	[InlineData("[]")]
	[InlineData("""{"locations":[]}""")]
	[InlineData("""{"locations":[{"id":"a","coord":["x"]}]}""")]
	public void An_answer_without_platforms_is_none(string json) => Assert.Empty(StopPlatforms.Parse(json, "de:14612:1", 51, 13));

	[Fact]
	public void The_position_is_asked_longitude_first() =>
		Assert.StartsWith("coord=13.766502%3A51.061717%3AWGS84", StopPlatforms.Query(51.061717, 13.766502), StringComparison.Ordinal);
}
