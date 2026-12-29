using DDjourneys.Core.Theming;

namespace DDjourneys.Support;

/// <summary>Colours as bytes, rounded: MAUI's own <c>ToRgb</c> and <c>ToHex</c> cut off and can be one step too dark.</summary>
internal static class ColorValues
{
	public static Rgb Bytes(this Color color) =>
		new((byte)Math.Round(color.Red * 255), (byte)Math.Round(color.Green * 255), (byte)Math.Round(color.Blue * 255));

	/// <summary>"#RRGGBB", without the alpha.</summary>
	public static string Hex(this Color color)
	{
		(byte r, byte g, byte b) = color.Bytes();

		return $"#{r:X2}{g:X2}{b:X2}";
	}

	public static Color ToColor(this Rgb color) => Color.FromRgb(color.R, color.G, color.B);
}
