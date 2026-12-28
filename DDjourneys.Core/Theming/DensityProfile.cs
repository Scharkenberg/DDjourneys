namespace DDjourneys.Core.Theming;

/// <summary>
/// One UI density: how much room controls, rows and pages take. The values written in the XAML are the reference; every profile
/// derives from them by factor (Normal is a little tighter than authored), so the XAML stays the one source of truth.
/// <para>
/// Two kinds of numbers: factors (applied to values written in XAML through <c>Dense.*</c>) and a token table
/// (the shared spacing and padding resources). Font sizes are deliberately not part of a density; text size
/// is its own axis.
/// </para>
/// </summary>
public sealed record DensityProfile
{
	public const string CompactId = "compact";
	public const string NormalId = "normal";
	public const string TouchId = "touch";

	/// <summary>Compact never shrinks a control below this (or below its authored size, if that is smaller): a fingertip is ~9 mm.</summary>
	public const double CompactHitFloor = 34;

	public static readonly DensityProfile Compact = new()
	{
		Id = CompactId,
		HeightFactor = 0.8,
		VerticalPaddingFactor = 0.45,
		HorizontalPaddingFactor = 0.8,
		SpaceXS = 2,
		SpaceS = 5,
		SpaceM = 7,
		SpaceL = 10,
		SpaceXL = 14,
		CardPadding = 9,
		PagePaddingHorizontal = 10,
		PagePaddingVertical = 6,
		FieldPaddingHorizontal = 10,
		FieldPaddingVertical = 5,
		SectionGap = 3,
		PaneWidth = 320
	};

	public static readonly DensityProfile Normal = new()
	{
		Id = NormalId,
		HeightFactor = 0.95,
		VerticalPaddingFactor = 0.9,
		HorizontalPaddingFactor = 0.95,
		SpaceXS = 3,
		SpaceS = 7,
		SpaceM = 11,
		SpaceL = 14,
		SpaceXL = 22,
		CardPadding = 12,
		PagePaddingHorizontal = 14,
		PagePaddingVertical = 10,
		FieldPaddingHorizontal = 12,
		FieldPaddingVertical = 7,
		SectionGap = 7
	};

	public static readonly DensityProfile Touch = new()
	{
		Id = TouchId,
		HeightFactor = 1.12,
		VerticalPaddingFactor = 1.4,
		HorizontalPaddingFactor = 1.05,
		SpaceXS = 4,
		SpaceS = 9,
		SpaceM = 14,
		SpaceL = 18,
		SpaceXL = 26,
		CardPadding = 16,
		PagePaddingHorizontal = 15,
		PagePaddingVertical = 14,
		FieldPaddingHorizontal = 15,
		FieldPaddingVertical = 11,
		SectionGap = 10
	};

	public static IReadOnlyList<DensityProfile> All { get; } = [Compact, Normal, Touch];

	public required string Id { get; init; }

	public required double HeightFactor { get; init; }

	public required double VerticalPaddingFactor { get; init; }

	public required double HorizontalPaddingFactor { get; init; }

	public required double SpaceXS { get; init; }

	public required double SpaceS { get; init; }

	public required double SpaceM { get; init; }

	public required double SpaceL { get; init; }

	public required double SpaceXL { get; init; }

	public required double CardPadding { get; init; }

	public required double PagePaddingHorizontal { get; init; }

	public required double PagePaddingVertical { get; init; }

	public required double FieldPaddingHorizontal { get; init; }

	public required double FieldPaddingVertical { get; init; }

	public required double SectionGap { get; init; }

	/// <summary>Width one of several pages side by side needs (dp): two fit a phone turned sideways from 720 on, a small one (667) only in Compact.</summary>
	public double PaneWidth { get; init; } = 360;

	public static DensityProfile Find(string? id) =>
		All.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase)) ?? Normal;

	/// <summary>Minimum height or width of a control. Shrinking stops at <see cref="CompactHitFloor"/>.</summary>
	public double Hit(double authored)
	{
		double scaled = Round(authored * HeightFactor);

		// Only Compact is held up by the floor; Normal is allowed to be a little tighter than authored (28 becomes 27).
		if (Id == CompactId)
		{
			scaled = Math.Max(scaled, Math.Min(authored, CompactHitFloor));
		}

		return scaled;
	}

	public double PaddingVertical(double authored) => Round(authored * VerticalPaddingFactor);

	public double PaddingHorizontal(double authored) => Round(authored * HorizontalPaddingFactor);

	private static double Round(double value) => Math.Round(value, MidpointRounding.AwayFromZero);
}
