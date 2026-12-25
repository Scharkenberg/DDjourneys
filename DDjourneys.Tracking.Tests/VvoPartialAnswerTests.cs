using System.Text.Json;
using DDjourneys.Core.Providers.Vvo.Serialization;

namespace DDjourneys.Tracking.Tests;

/// <summary>
/// Answers the fault-injection pass found to break the parsers (2026-12-25): a JSON null where a point string normally
/// stands threw a NullReferenceException instead of being skipped.
/// </summary>
public sealed class VvoPartialAnswerTests
{
	[Fact]
	public void NullPointEntriesDoNotThrow()
	{
		var response = JsonSerializer.Deserialize(
			"""{"Points":[null,"33000037||Dresden|Postplatz|5657516|4621304|0||"],"Status":{"Code":"Ok"}}""",
			VvoJsonContext.Default.VvoPointResponse);

		Assert.NotNull(response);
		Assert.Equal(2, response.Points.Count);
		Assert.Equal("Postplatz", response.Points[1].Name);
		Assert.Equal(string.Empty, response.Points[0].Id);
	}
}
