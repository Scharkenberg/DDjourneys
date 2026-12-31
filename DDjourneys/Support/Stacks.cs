namespace DDjourneys.Support;

/// <summary>What large text in a narrow pane changes in a grid; both read tokens <see cref="Narrow"/> writes on the pane.</summary>
public static class Stacks
{
	/// <summary>
	/// On a grid of two columns, <c>{DynamicResource Stacked}</c>: what stands in the second one goes below the first, each
	/// with the whole width. The grid names two rows; their spacing comes with the second one.
	/// </summary>
	public static readonly BindableProperty BelowProperty = BindableProperty.CreateAttached("Below", typeof(bool), typeof(Stacks), false,
		propertyChanged: (grid, _, below) => Place((Grid)grid, (bool)below));

	/// <summary>On a row of a timeline, <c>{DynamicResource TimeColumn}</c>: the width of its first column, the time's (written after ColumnDefinitions).</summary>
	public static readonly BindableProperty TimeProperty = BindableProperty.CreateAttached("Time", typeof(double), typeof(Stacks), 76d,
		propertyChanged: (grid, _, width) => { if (((Grid)grid).ColumnDefinitions is [{ } column, ..]) column.Width = (double)width; });

	public static bool GetBelow(BindableObject b) => (bool)b.GetValue(BelowProperty);
	public static void SetBelow(BindableObject b, bool v) => b.SetValue(BelowProperty, v);
	public static double GetTime(BindableObject b) => (double)b.GetValue(TimeProperty);
	public static void SetTime(BindableObject b, double v) => b.SetValue(TimeProperty, v);

	private static void Place(Grid grid, bool below)
	{
		foreach (IView view in grid)
		{
			if (view is not View child || (Grid.GetColumn(child) == 0 && Grid.GetRow(child) == 0))
			{
				if (view is View first) Grid.SetColumnSpan(first, below ? 2 : 1);
				continue;
			}

			Grid.SetRow(child, below ? 1 : 0);
			Grid.SetColumn(child, below ? 0 : 1);
			Grid.SetColumnSpan(child, below ? 2 : 1);
		}

		grid.RowSpacing = below ? grid.ColumnSpacing : 0;
	}
}
