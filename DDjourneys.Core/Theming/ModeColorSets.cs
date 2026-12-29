namespace DDjourneys.Core.Theming;

/// <summary>One of the four line-colour sets: the standard colours, or a remap that stays distinct for one kind of
/// colour-vision deficiency. The keys are the transport modes (the "line colours" of chips, map lines and legends).</summary>
public enum ColourVisionSet
{
	Standard = 0,

	/// <summary>Safe for deuteranopia (red-green, the most common).</summary>
	Deuteranopia,

	/// <summary>Safe for protanopia (red-green).</summary>
	Protanopia,

	/// <summary>Safe for tritanopia (blue-yellow, rare).</summary>
	Tritanopia
}

/// <summary>
/// The line colours of the transport modes, as one switchable set. The three remaps are chosen so that under the
/// simulated deficiency (Viénot 1999 for red-green, Machado 2009 for blue-yellow) every pair of modes differs by at least
/// 12 CIE-Lab units (10 under the other two) and every colour has a contrast of 4.5:1 or more with white text. Check
/// that again when a colour changes.
/// </summary>
public static class ModeColorSets
{
	public const string StandardId = "standard";
	public const string DeuteranopiaId = "deuteranopia";
	public const string ProtanopiaId = "protanopia";
	public const string TritanopiaId = "tritanopia";

	public static string IdOf(ColourVisionSet set) =>
		set switch
		{
			ColourVisionSet.Deuteranopia => DeuteranopiaId,
			ColourVisionSet.Protanopia => ProtanopiaId,
			ColourVisionSet.Tritanopia => TritanopiaId,
			_ => StandardId
		};

	public static ColourVisionSet Of(string? id) =>
		id switch
		{
			DeuteranopiaId => ColourVisionSet.Deuteranopia,
			ProtanopiaId => ColourVisionSet.Protanopia,
			TritanopiaId => ColourVisionSet.Tritanopia,
			_ => ColourVisionSet.Standard
		};

	/// <summary>The eight line colours of a set, in the fixed order of <see cref="Modes"/> (the Tokens.xaml order).</summary>
	public static IReadOnlyList<Rgb> ColorsOf(ColourVisionSet set) =>
		set switch
		{
			ColourVisionSet.Deuteranopia => Deuteranopia,
			ColourVisionSet.Protanopia => Protanopia,
			ColourVisionSet.Tritanopia => Tritanopia,
			_ => Standard
		};

	/// <summary>The mode names in the fixed order of the colour tables (the Tokens.xaml resource keys).</summary>
	public static IReadOnlyList<string> Modes { get; } =
		["Tram", "Bus", "Suburban", "Train", "Ferry", "CableCar", "Walk", "Bike"];

	/// <summary>The standard colours, exactly the values of Tokens.xaml (ModeTram ... ModeBike).</summary>
	public static readonly IReadOnlyList<Rgb> Standard =
	[
		new(0xB3, 0x26, 0x1E), // Tram
		new(0x6B, 0x3F, 0xA0), // Bus
		new(0x1F, 0x7A, 0x4D), // Suburban
		new(0x4B, 0x5B, 0x66), // Train
		new(0x1D, 0x5F, 0xA8), // Ferry
		new(0x8A, 0x5A, 0x00), // CableCar
		new(0x5B, 0x6B, 0x74), // Walk
		new(0x0F, 0x76, 0x6E) // Bike
	];

	/// <summary>Deuteranopia-safe: separated along lightness and the blue-yellow axis (the red-green axis collapses).</summary>
	public static readonly IReadOnlyList<Rgb> Deuteranopia =
	[
		new(0x00, 0x1F, 0x4D), // Tram: very dark navy
		new(0x6E, 0x10, 0x70), // Bus: violet
		new(0x5C, 0x0A, 0x0A), // Suburban: very dark red
		new(0x62, 0x76, 0x83), // Train: grey-blue
		new(0x2E, 0x6F, 0xB7), // Ferry: mid blue
		new(0x8F, 0x6E, 0x00), // CableCar: dark yellow
		new(0x3A, 0x4A, 0x55), // Walk: dark slate
		new(0x0F, 0x4C, 0x2E) // Bike: dark green
	];

	/// <summary>Protanopia-safe: lightness and blue-yellow again, with the greens dark enough to stay apart.</summary>
	public static readonly IReadOnlyList<Rgb> Protanopia =
	[
		new(0x6E, 0x10, 0x70), // Tram: violet
		new(0x00, 0x1F, 0x4D), // Bus: very dark navy
		new(0x14, 0x60, 0x3A), // Suburban: dark green
		new(0x62, 0x76, 0x83), // Train: grey-blue
		new(0x2E, 0x6F, 0xB7), // Ferry: mid blue
		new(0x8F, 0x6E, 0x00), // CableCar: dark yellow
		new(0x3A, 0x4A, 0x55), // Walk: dark slate
		new(0x5C, 0x0A, 0x0A) // Bike: very dark red
	];

	/// <summary>Tritanopia-safe: lightness and the red-green axis (the blue-yellow axis collapses).</summary>
	public static readonly IReadOnlyList<Rgb> Tritanopia =
	[
		new(0x8F, 0x2A, 0x2A), // Tram: red
		new(0x4A, 0x0E, 0x8C), // Bus: dark violet
		new(0x1C, 0x7A, 0x4A), // Suburban: green
		new(0x62, 0x76, 0x83), // Train: grey-blue
		new(0x00, 0x1F, 0x4D), // Ferry: very dark navy
		new(0x8F, 0x6E, 0x00), // CableCar: dark yellow
		new(0x3A, 0x4A, 0x55), // Walk: dark slate
		new(0xB0, 0x4F, 0xA0) // Bike: magenta
	];
}
