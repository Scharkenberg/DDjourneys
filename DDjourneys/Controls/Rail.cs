namespace DDjourneys.Controls;

/// <summary>
/// The rail of a timeline: a line for a vehicle, a row of dots for a walk. A <see cref="BoxView"/> in every other
/// respect (size, <see cref="BoxView.Color"/>); <see cref="PlainBoxHandler"/> draws the dots.
/// </summary>
public sealed partial class Rail : BoxView
{
	public static readonly BindableProperty IsDottedProperty = BindableProperty.Create(nameof(IsDotted), typeof(bool),
		typeof(Rail), false, propertyChanged: (rail, _, _) => ((Rail)rail).Handler?.UpdateValue(nameof(IShapeView.Shape)));

	public bool IsDotted { get => (bool)GetValue(IsDottedProperty); set => SetValue(IsDottedProperty, value); }

	/// <summary>The end that meets a stop's ring, set once from XAML: a dot the ring would cut is left out there.</summary>
	public RailEnd Ring { get; set; }

	/// <summary>Whether the dot whose middle is at <paramref name="y"/> is drawn in a piece of this height.</summary>
	internal static bool Draws(RailEnd ring, double y, double height, double radius) => ring switch
	{
		RailEnd.Top => y >= radius * 2,
		RailEnd.Bottom => y <= height - radius * 2,
		_ => true
	};
}

public enum RailEnd { None, Top, Bottom }
