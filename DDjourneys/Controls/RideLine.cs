using DDjourneys.Support;
using Microsoft.Maui.Layouts;

namespace DDjourneys.Controls;

/// <summary>
/// A ride in one line: its chip, where it goes, how full it is, where the vehicle is (four children, in this order). A
/// direction that does not fit between the others stands below them with the whole width: never cut, never broken in a word.
/// </summary>
public sealed partial class RideLine : Layout
{
	public static readonly BindableProperty SpacingProperty = BindableProperty.Create(nameof(Spacing), typeof(double),
		typeof(RideLine), 0d, propertyChanged: (bindable, _, _) => ((RideLine)bindable).InvalidateMeasure());

	public double Spacing { get => (double)GetValue(SpacingProperty); set => SetValue(SpacingProperty, value); }

	protected override ILayoutManager CreateLayoutManager() => new Manager(this);

	private sealed class Manager(RideLine layout) : ILayoutManager
	{
		private bool _below;

		private static Size Of(IView view, double width) =>
			view.Visibility == Visibility.Collapsed ? Size.Zero : view.Measure(width, double.PositiveInfinity);

		/// <summary>The room of a view with the gap before it; none for one that is not shown.</summary>
		private double Taken(double width) => width > 0 ? width + layout.Spacing : 0;

		public Size Measure(double widthConstraint, double heightConstraint)
		{
			Size chip = Of(layout[0], double.PositiveInfinity);
			Size dots = Of(layout[2], double.PositiveInfinity);
			Size pin = Of(layout[3], double.PositiveInfinity);
			Size text = Of(layout[1], double.PositiveInfinity);

			// The pin comes when the vehicle is found: its room counts before, or the direction would move then.
			double kept = pin.Width > 0 ? pin.Width : Density.Profile.Hit(36);
			double row = Math.Max(chip.Height, Math.Max(dots.Height, pin.Height));

			_below = chip.Width + Taken(text.Width) + Taken(dots.Width) + Taken(kept) > widthConstraint;

			if (_below) text = Of(layout[1], widthConstraint);

			return new(double.IsFinite(widthConstraint) ? widthConstraint : chip.Width + Taken(text.Width) + Taken(dots.Width) + Taken(kept),
				_below ? row + text.Height : Math.Max(row, text.Height));
		}

		public Size ArrangeChildren(Rect bounds)
		{
			IView chip = layout[0], text = layout[1], dots = layout[2], pin = layout[3];
			double row = _below ? bounds.Height - text.DesiredSize.Height : bounds.Height;
			double right = bounds.Right;

			foreach (IView view in (IView[])[pin, dots])
			{
				if (view.Visibility == Visibility.Collapsed) continue;

				double width = view.DesiredSize.Width;
				view.Arrange(new(right - width, bounds.Y, width, row));
				right -= width + layout.Spacing;
			}

			chip.Arrange(new(bounds.X, bounds.Y, chip.DesiredSize.Width, row));

			if (text.Visibility == Visibility.Collapsed) return bounds.Size;

			double left = bounds.X + chip.DesiredSize.Width + layout.Spacing;
			text.Arrange(_below ? new(bounds.X, bounds.Y + row, bounds.Width, text.DesiredSize.Height)
				: new(left, bounds.Y, Math.Max(0, right - left), row));

			return bounds.Size;
		}
	}
}
