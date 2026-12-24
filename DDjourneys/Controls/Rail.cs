namespace DDjourneys.Controls;

/// <summary>
/// The rail of a timeline: a line for a vehicle, a row of dots for a walk. A <see cref="BoxView"/> in every other
/// respect (size, <see cref="BoxView.Color"/>); only the drawn shape differs.
/// </summary>
public sealed partial class Rail : BoxView, IShape
{
	private const double Step = 9;

	public static readonly BindableProperty IsDottedProperty = BindableProperty.Create(nameof(IsDotted), typeof(bool),
		typeof(Rail), false, propertyChanged: (rail, _, _) => ((Rail)rail).Handler?.UpdateValue(nameof(IShapeView.Shape)));

	public bool IsDotted { get => (bool)GetValue(IsDottedProperty); set => SetValue(IsDottedProperty, value); }

	PathF IShape.PathForBounds(Rect bounds)
	{
		var path = new PathF();

		if (!IsDotted)
		{
			path.AppendRectangle(bounds);
			return path;
		}

		// Spread evenly over the height, so the dots go on in step from one row to the next.
		int dots = Math.Max(1, (int)Math.Round(bounds.Height / Step));
		double step = bounds.Height / dots;

		for (int i = 0; i < dots; i++)
		{
			path.AppendCircle((float)bounds.Center.X, (float)(bounds.Y + ((i + 0.5) * step)), (float)(bounds.Width / 2));
		}

		return path;
	}
}
