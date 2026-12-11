namespace DDjourneys.Core.Theming;

/// <summary>
/// Windows 11 window material (Mica, Mica Alt, desktop Acrylic) and how far it reaches into the app.
/// <para>
/// Following the Fluent layering guidance, the material is the base layer of the window and everything that
/// should show it must be transparent; surfaces on top of it are low-opacity layers of the palette, not opaque
/// fills. This table decides how transparent each palette role becomes. Roles: <c>Bg</c> (page background),
/// <c>Surface</c> (cards, panels), <c>Raised</c> (chips, fields, buttons at rest).
/// </para>
/// </summary>
public static class MaterialProfile
{
	public const string None = "none";
	public const string Mica = "mica";
	public const string MicaAlt = "micaalt";
	public const string Acrylic = "acrylic";

	/// <summary>Only the page background is the material; cards stay solid (calmest).</summary>
	public const string Backdrop = "backdrop";

	/// <summary>Fluent card pattern: cards are low-opacity layers over the material.</summary>
	public const string Layered = "layered";

	/// <summary>Everything is a thin layer over the material (most of it shows through).</summary>
	public const string Immersive = "immersive";

	public static IReadOnlyList<string> Materials { get; } = [None, Mica, MicaAlt, Acrylic];

	public static IReadOnlyList<string> Coverages { get; } = [Backdrop, Layered, Immersive];

	public static string NormalizeMaterial(string? id) =>
		Materials.FirstOrDefault(item => string.Equals(item, id, StringComparison.OrdinalIgnoreCase)) ?? Mica;

	public static string NormalizeCoverage(string? id) =>
		Coverages.FirstOrDefault(item => string.Equals(item, id, StringComparison.OrdinalIgnoreCase)) ?? Layered;

	/// <summary>Opacity (0..255) of a palette role under a material. Opaque when there is no material.</summary>
	public static byte Alpha(string material, string coverage, string role, bool dark)
	{
		if (NormalizeMaterial(material) == None)
		{
			return 255;
		}

		if (role == "Bg")
		{
			return 0;
		}

		bool acrylic = NormalizeMaterial(material) == Acrylic;

		// Thin layers: the first release (0.56-0.90) hid the material behind nearly opaque cards. A card is a sheet of
		// tinted glass now, chips and fields on it a little denser so that text on them stays easy to read.
		double opacity =
			(NormalizeCoverage(coverage), role) switch
			{
				(Backdrop, _) => 1,
				(Layered, "Surface") => acrylic ? (dark ? 0.40 : 0.50) : (dark ? 0.50 : 0.60),
				(Layered, "Raised") => acrylic ? (dark ? 0.62 : 0.70) : (dark ? 0.72 : 0.80),
				(Immersive, "Surface") => acrylic ? (dark ? 0.20 : 0.28) : (dark ? 0.30 : 0.38),
				(Immersive, "Raised") => acrylic ? (dark ? 0.42 : 0.52) : (dark ? 0.52 : 0.62),
				_ => 1
			};

		return (byte)Math.Round(opacity * 255, MidpointRounding.AwayFromZero);
	}

	/// <summary>
	/// How the backdrop itself is rendered: the opacity of its tint and of its luminosity layer (both 0..1: lower
	/// lets more of the wallpaper or the windows behind through) and how much of the accent colour is mixed into the tint.
	/// The system's own defaults are tuned to be hardly noticeable; the app asks for more, and more the further the
	/// material reaches into the app (<see cref="Backdrop"/> calm, <see cref="Immersive"/> pronounced).
	/// </summary>
	public static BackdropLook Look(string material, string coverage, bool dark)
	{
		string kind = NormalizeMaterial(material);
		bool acrylic = kind == Acrylic;

		BackdropLook look =
			(NormalizeCoverage(coverage), acrylic) switch
			{
				(Backdrop, false) => new(dark ? 0.62 : 0.46, 1.00, 0.06),
				(Layered, false) => new(dark ? 0.44 : 0.30, 0.92, 0.12),
				(Immersive, false) => new(dark ? 0.26 : 0.16, 0.80, 0.20),
				(Backdrop, true) => new(dark ? 0.52 : 0.40, 0.78, 0.08),
				(Layered, true) => new(dark ? 0.36 : 0.26, 0.58, 0.16),
				_ => new(dark ? 0.22 : 0.14, 0.38, 0.26)
			};

		// Mica and Mica Alt are two different strengths of the same idea, and the names say which: Mica is the calm base
		// (the palette's own colour, only a hint of the accent and of the wallpaper), Mica Alt the pronounced one (more
		// of the accent in the tint, the tint thinner so that the wallpaper's colour reaches further). The steps are
		// small on purpose: the coverage level stays the main control, this is the finer one.
		return kind switch
		{
			Mica => new(Clamp(look.TintOpacity * 1.10), look.LuminosityOpacity, look.AccentMix * 0.60),
			MicaAlt => new(Clamp(look.TintOpacity * 0.90), Clamp(look.LuminosityOpacity * 0.94), Clamp(look.AccentMix * 1.15)),
			_ => look
		};
	}

	/// <summary>
	/// The backdrop tint: the page background with a share of the accent's HUE. The mix keeps the background's
	/// lightness (a pale accent no longer lifts a dark tint into grey, a dark one no longer dims a light tint), and a
	/// vivid accent (neon lime, hot pink) is mixed in at up to half the share, so the glass is coloured, never painted.
	/// </summary>
	public static Rgb Tint(Rgb background, Rgb accent, double mix)
	{
		double chroma = (Math.Max(accent.R, Math.Max(accent.G, accent.B)) - Math.Min(accent.R, Math.Min(accent.G, accent.B))) / 255.0;
		double damp = chroma > 0.6 ? 1 - ((chroma - 0.6) * 1.25) : 1;
		Rgb mixed = background.Mix(accent, Clamp(mix) * damp);
		double have = mixed.Luminance;

		if (have < 1e-6)
		{
			return mixed;
		}

		double scale = background.Luminance / have;

		return new(Scaled(mixed.R, scale), Scaled(mixed.G, scale), Scaled(mixed.B, scale));
	}

	private static byte Scaled(byte channel, double scale)
	{
		double c = channel / 255.0;
		double linear = (c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4)) * scale;
		linear = Math.Clamp(linear, 0, 1);
		double encoded = linear <= 0.0031308 ? linear * 12.92 : (1.055 * Math.Pow(linear, 1 / 2.4)) - 0.055;

		return (byte)Math.Round(encoded * 255, MidpointRounding.AwayFromZero);
	}

	private static double Clamp(double value) => Math.Clamp(value, 0, 1);
}

/// <summary>Opacity of the tint (0..1), opacity of the luminosity layer (0..1) and the share of the accent colour in the tint (0..1).</summary>
public readonly record struct BackdropLook(double TintOpacity, double LuminosityOpacity, double AccentMix);
