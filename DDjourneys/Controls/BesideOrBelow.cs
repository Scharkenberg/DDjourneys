using DDjourneys.Support;
using Microsoft.Maui.Layouts;

namespace DDjourneys.Controls;

/// <summary>
/// Two views, the second beside the first where the width allows it and below it otherwise: a phone on its side has
/// width to give and no height. Decided while measuring, so nothing is laid out twice and nothing jumps.
/// </summary>
public sealed partial class BesideOrBelow : Layout
{
	public static readonly BindableProperty SpacingProperty = BindableProperty.Create(nameof(Spacing), typeof(double),
		typeof(BesideOrBelow), 0d, propertyChanged: (bindable, _, _) => ((BesideOrBelow)bindable).InvalidateMeasure());

	public double Spacing { get => (double)GetValue(SpacingProperty); set => SetValue(SpacingProperty, value); }

	/// <summary>The width from which on the two stand beside each other (at the normal text size).</summary>
	public double From
	{
		get;
		set
		{
			field = value;
			InvalidateMeasure();
		}
	} = double.PositiveInfinity;

	/// <summary>
	/// The width of the second view (at the normal text size), below the first at most that much, from the left; 0: half
	/// of the room beside the first, all of it below.
	/// </summary>
	public double SecondWidth { get; set; }

	/// <summary>Room above the first view where it stands above the second (at the normal density); beside it, both are centred.</summary>
	public double Above { get; set; }

	protected override ILayoutManager CreateLayoutManager() => new Manager(this);

	private sealed class Manager(BesideOrBelow layout) : ILayoutManager
	{
		/// <summary>iOS has no icon at a field's far end: below, the fields are as wide as the card.</summary>
		private static bool FillsBelow => OperatingSystem.IsIOS();

		private double Top => Density.Profile.PaddingVertical(layout.Above);

		/// <summary>Without the first view the second has the place alone.</summary>
		private bool IsAlone => layout[0].Visibility == Visibility.Collapsed;

		/// <summary>Whether the second view stands beside the first, and its width.</summary>
		private (bool Beside, double Second) Split(double width)
		{
			double text = Math.Max(1, SystemAccessibility.TextScale * Theme.TextFactor);
			bool beside = double.IsFinite(width) && width >= layout.From * text && !IsAlone;

			return (beside, layout.SecondWidth > 0 && (beside || !FillsBelow) ? Math.Min(width, layout.SecondWidth * text)
				: beside ? (width - layout.Spacing) / 2 : width);
		}

		public Size Measure(double widthConstraint, double heightConstraint)
		{
			IView first = layout[0], second = layout[1];

			(bool beside, double width) = Split(widthConstraint);

			if (beside)
			{
				Size left = first.Measure(widthConstraint - layout.Spacing - width, double.PositiveInfinity);
				Size right = second.Measure(width, double.PositiveInfinity);

				return new(widthConstraint, Math.Max(left.Height, right.Height));
			}

			Size below = second.Measure(width, double.PositiveInfinity);

			if (IsAlone) return new(double.IsFinite(widthConstraint) ? widthConstraint : below.Width, below.Height);

			Size above = first.Measure(widthConstraint, double.PositiveInfinity);

			return new(double.IsFinite(widthConstraint) ? widthConstraint : Math.Max(above.Width, below.Width),
				Top + above.Height + layout.Spacing + below.Height);
		}

		public Size ArrangeChildren(Rect bounds)
		{
			IView first = layout[0], second = layout[1];

			(bool beside, double width) = Split(bounds.Width);

			if (beside)
			{
				first.Arrange(new(bounds.X, bounds.Y, bounds.Width - layout.Spacing - width, bounds.Height));
				second.Arrange(new(bounds.Right - width, bounds.Y, width, bounds.Height));
			}
			else
			{
				double top = 0;

				if (!IsAlone)
				{
					first.Arrange(new(bounds.X, bounds.Y + Top, bounds.Width, first.DesiredSize.Height));
					top = Top + first.DesiredSize.Height + layout.Spacing;
				}

				second.Arrange(new(bounds.X, bounds.Y + top, width, second.DesiredSize.Height));
			}

			return bounds.Size;
		}
	}
}
