using DDjourneys.Core.Providers.Vvo.Parsing;

namespace DDjourneys.Tracking.Tests;

/// <summary>The cleaning of provider notices: markup goes, the text stays - also where the text itself has angle brackets.</summary>
public sealed class VvoNoticeParserTests
{
	[Fact]
	public void Tags_are_removed_and_their_text_stays()
	{
		string text = VvoNoticeParser.Parse("<p>Umleitung <b>Linie 11</b></p>");

		Assert.Contains("Umleitung", text, StringComparison.Ordinal);
		Assert.Contains("Linie 11", text, StringComparison.Ordinal);
		Assert.DoesNotContain("<", text, StringComparison.Ordinal);
	}

	[Fact]
	public void A_comparison_sign_is_text_not_a_tag()
	{
		string text = VvoNoticeParser.Parse("<p>Wartezeit < 10 min<br>Ersatzbus ab Postplatz</p>");

		Assert.Contains("Wartezeit < 10 min", text, StringComparison.Ordinal);
		Assert.Contains("Ersatzbus ab Postplatz", text, StringComparison.Ordinal);
		Assert.DoesNotContain("<br", text, StringComparison.Ordinal);
		Assert.DoesNotContain("</p", text, StringComparison.Ordinal);
	}

	[Fact]
	public void An_unfinished_tag_does_not_let_later_markup_through()
	{
		string text = VvoNoticeParser.Parse("<p>Halt entfällt <a href=\"x>weiter</p><p>Zweiter <b>Absatz</b></p>");

		Assert.Contains("Halt entfällt", text, StringComparison.Ordinal);
		Assert.DoesNotContain("<b>", text, StringComparison.Ordinal);
	}
}
