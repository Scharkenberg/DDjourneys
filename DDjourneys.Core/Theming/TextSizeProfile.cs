namespace DDjourneys.Core.Theming;

/// <summary>
/// The app's own text size: a factor on the type-scale tokens of Tokens.xaml, and on minimum sizes and rows, so that
/// larger text is not clipped.
/// </summary>
public static class TextSizeProfile
{
	public const string NormalId = "normal";
	public const string LargeId = "large";
	public const string LargestId = "largest";

	public static string Normalize(string? id) =>
		id switch
		{
			LargeId => LargeId,
			LargestId => LargestId,
			_ => NormalId
		};

	/// <summary>The factor of one step on the app's own tokens (and of the row scaling that goes with it).</summary>
	public static double FactorOf(string? id) =>
		Normalize(id) switch
		{
			LargeId => 1.17,
			LargestId => 1.34,
			_ => 1.0
		};

	/// <summary>The seven type-scale tokens (Tokens.xaml keys) with their designed values.</summary>
	public static IReadOnlyList<(string Key, double Size)> Tokens { get; } =
	[
		("FontMicro", 12),
		("FontCaption", 14),
		("FontBody", 16),
		("FontSubtitle", 18),
		("FontTitle", 24),
		("FontHeadline", 28),
		("FontTime", 28)];
}
