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
}
