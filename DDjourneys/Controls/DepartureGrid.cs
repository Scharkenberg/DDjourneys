using DDjourneys.Support;

namespace DDjourneys.Controls;

/// <summary>
/// A departure: chip, direction, platform, occupancy, warning, time and countdown (seven children, in this order). With
/// large text in a narrow pane (<see cref="IsStacked"/>) the time stands under the direction instead of beside it: half
/// a name fits there, broken inside a word.
/// </summary>
public sealed partial class DepartureGrid : Grid
{
	public static readonly BindableProperty IsStackedProperty = BindableProperty.Create(nameof(IsStacked), typeof(bool),
		typeof(DepartureGrid), false, propertyChanged: (grid, _, value) => ((DepartureGrid)grid).Place((bool)value));

	public DepartureGrid()
	{
		ColumnDefinitions = [new(GridLength.Auto), new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto), new(GridLength.Auto)];
		RowDefinitions = [new(GridLength.Star), new(GridLength.Auto), new(GridLength.Auto), new(GridLength.Auto), new(GridLength.Star)];
		RowSpacing = 0;
	}

	public bool IsStacked { get => (bool)GetValue(IsStackedProperty); set => SetValue(IsStackedProperty, value); }

	private void Place(bool stacked)
	{
		View platform = (View)this[2], occupancy = (View)this[3], time = (View)this[5], countdown = (View)this[6];

		Put(platform, stacked ? 3 : 2, 1);
		Put(occupancy, stacked ? 3 : 2, 2);
		Put(time, stacked ? 2 : 1, stacked ? 1 : 4);
		Put(countdown, 2, stacked ? 2 : 4);

		time.Margin = new Thickness(stacked ? 0 : 8, 0, 0, 0);
		// One width for every row puts the times beside the names in one column; under the names they are in one anyway.
		time.MinimumWidthRequest = stacked ? 0 : Format.TimeWidth;

		countdown.HorizontalOptions = stacked ? LayoutOptions.End : LayoutOptions.Fill;
		countdown.VerticalOptions = stacked ? LayoutOptions.Center : LayoutOptions.Fill;
	}

	private static void Put(BindableObject view, int row, int column)
	{
		SetRow(view, row);
		SetColumn(view, column);
	}
}
