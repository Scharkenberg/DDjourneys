using Microsoft.Maui.Controls.Shapes;

namespace DDjourneys.Support;

/// <summary>
/// The app's corner radii. iOS wears the system's round shapes (cards, controls, sheets, buttons with round ends) at the
/// same sizes; the other platforms keep the small corners. A shape is made anew for every element that asks.
/// </summary>
public static class Corners
{
#if IOS
	public const double Control = 12;
	public const double Chip = 100;
	public const double Card = 16;
	public const double Sheet = 28;

	/// <summary>Half of a button's normal height (<c>HitButton</c>): round ends; <see cref="Dense"/> follows text size and density.</summary>
	public const int Button = 18;
#else
	public const double Control = 4;
	public const double Chip = Control;
	public const double Card = 6;
	public const double Sheet = 8;
	public const int Button = 4;
#endif

	public static RoundRectangle ControlShape => new() { CornerRadius = Control };

	/// <summary>Tappable chips and icon buttons: on iOS round ends, like the buttons they stand beside.</summary>
	public static RoundRectangle ChipShape => new() { CornerRadius = Chip };

	public static RoundRectangle CardShape => new() { CornerRadius = Card };

	public static RoundRectangle SheetShape => new() { CornerRadius = Sheet };

	public static RoundRectangle RoundShape => new() { CornerRadius = 100 };
}
