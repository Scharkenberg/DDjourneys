using DDjourneys.Core.Services;

namespace DDjourneys.Tracking.Tests;

/// <summary>Line names sort as a passenger reads them: numbers by value, letters before their number.</summary>
public class LineOrderTests
{
	[Fact]
	public void NumbersSortByValue()
	{
		string[] lines = ["360", "11", "2", "140", "1", "333", "12", "3"];

		Assert.Equal(["1", "2", "3", "11", "12", "140", "333", "360"], lines.Order(LineOrder.Instance));
	}

	[Fact]
	public void LetteredLinesSortByTheirNumber()
	{
		string[] lines = ["S 11", "s2", "EV1", "S 1", "62", "RE50", "RE 3"];

		Assert.Equal(["62", "EV1", "RE 3", "RE50", "S 1", "s2", "S 11"], lines.Order(LineOrder.Instance));
	}
}
