namespace DDjourneys.Support;

/// <summary>
/// The pane frame of a <see cref="PanePage"/>: any number of panes (up to <see cref="PaneRules.MaxPanes"/>) side by side.
/// <para>
/// The frame is one plain grid and the panes are its children: they only ever change cell, never parent (a view handed
/// to another parent breaks native layout on Windows). Columns follow the width alone, so any wide window - a tablet, a
/// desktop, a phone turned sideways - gets its columns without fold machinery.
/// </para>
/// <para>
/// The fold comes from <see cref="Folds"/>, asked again after every change of size or posture.
/// </para>
/// <para>
/// No fold: equal columns. A vertical fold: the panes are split between the two sides, each side as many as fit (at least
/// one), the deepest on the right side; the fold itself stays empty. On a tri-fold one of the two folds counts, and
/// the side holding two sections gets two equal columns, whose border falls on the other fold. A horizontal fold
/// (tabletop): the deepest pane above it, the others in columns below it, where the hands are.
/// </para>
/// <para>
/// The panes' headers stand in one row above the frame (<see cref="Heads"/>), in the same columns; in tabletop only the
/// pane above the fold has one.
/// </para>
/// </summary>
internal sealed partial class PaneFrame : Grid
{
	private readonly List<BoxView> _lines = [];
	private readonly Grid _heads;
	private List<View> _visibleHeads = [];
	private IReadOnlyList<View> _visible = [];
	private string? _shape;
	private (int Row, int Column, int Span)[] _cells = [];
	private double[] _lefts = [];
	private bool _leftsRelative;

	public PaneFrame(Grid heads)
	{
		_heads = heads;
		Heads = [.. heads.Children.Cast<View>()];
		IsClippedToBounds = true;
		ColumnSpacing = 0;
		RowSpacing = 0;

		// The frame is the page's direct content: it keeps everything out of the status and navigation bars itself,
		// from the first layout on (nested layouts only picked the insets up after a later re-layout).
#if IOS
		// Top and bottom belong to the pages: they scroll on under the header and the floating tab bar (FramedPage).
		SafeAreaEdges = new SafeAreaEdges(SafeAreaRegions.Container, SafeAreaRegions.None, SafeAreaRegions.Container, SafeAreaRegions.None);
#else
		SafeAreaEdges = SafeAreaEdges.Container;
#endif

		// Absolute columns on a fold follow the width.
		SizeChanged += (_, _) =>
		{
			Relayout();
			LookForFold();
		};

		// Only while the frame is on a page that stands in a window: the event is static.
		Loaded += (_, _) =>
		{
			Folds.Changed -= OnFoldsChanged;
			Folds.Changed += OnFoldsChanged;
			Theme.Changed -= OnTokensChanged;
			Theme.Changed += OnTokensChanged;
			Density.Changed -= OnDensityChanged;
			Density.Changed += OnDensityChanged;
			LookForFold();
			FitTokens();
		};
		Unloaded += (_, _) =>
		{
			Folds.Changed -= OnFoldsChanged;
			Theme.Changed -= OnTokensChanged;
			Density.Changed -= OnDensityChanged;
		};
	}

	/// <summary>The fold in this frame, or <see cref="FoldLayout.None"/>.</summary>
	public FoldLayout Fold { get; private set; } = FoldLayout.None;

	/// <summary>How many panes fit may have changed without a change of size: another fold (raised after the layout pass) or density.</summary>
	public event EventHandler? RoomChanged;

	/// <summary>How many panes the frame can show now, given the count shown now (for the width margin).</summary>
	public int Capacity(int current)
	{
		double width = Width;

		if (width <= 0) return 1;

		FoldLayout fold = Fold;

		if (fold.Exists && fold.Vertical)
		{
			return Math.Min(PaneRules.MaxPanes,
				PaneRules.Region(fold.Offset) + PaneRules.Region(width - fold.Offset - fold.Gap));
		}

		if (fold.Exists)
		{
			// Tabletop: one pane above the fold, the others side by side below it; only where the width already splits.
			int below = PaneRules.Columns(width, Math.Max(1, current - 1));

			return below >= 2 ? Math.Min(PaneRules.MaxPanes, below + 1) : below;
		}

		return PaneRules.Columns(width, current);
	}

	/// <summary>The deepest pane stands above a horizontal fold, the others below it.</summary>
	private bool IsTabletop => _visible.Count >= 2 && Fold is { Exists: true, Vertical: false };

	/// <summary>The headers in view, left to right: one per visible pane, or the one of the pane above a fold.</summary>
	public List<View> Heads { get; private set; }

	/// <summary>Shows <paramref name="visible"/> (left to right; the last is the deepest) in their cells, and their headers above.</summary>
	public void Layout(List<View> visible, List<View> heads)
	{
		_visible = visible;
		_visibleHeads = heads;
		Relayout();
	}

	/// <summary>Left edge of the cell of visible pane <paramref name="index"/> in the current layout (for motion).</summary>
	public double LeftOf(int index)
	{
		if (index < 0 || index >= _lefts.Length) return 0;

		double width = Width;

		return _leftsRelative ? _lefts[index] * width : _lefts[index];
	}

	private void OnFoldsChanged(object? sender, EventArgs e) => Dispatcher.Dispatch(ReadFold);

	/// <summary>After the layout pass: only then the frame stands where the fold is measured from.</summary>
	private void LookForFold()
	{
		if (Folds.Possible || Fold.Exists) Dispatcher.Dispatch(ReadFold);
	}

	private void ReadFold()
	{
		FoldLayout fold = Folds.Across(this);

		if (fold == Fold) return;

		Fold = fold;
		_shape = null;
		Relayout();
		RoomChanged?.Invoke(this, EventArgs.Empty);
	}

	private void OnTokensChanged(object? sender, EventArgs e) => FitTokens();

	private void OnDensityChanged(object? sender, EventArgs e)
	{
		FitTokens();
		RoomChanged?.Invoke(this, EventArgs.Empty);
	}

	/// <summary>Every pane gets the tokens its own width asks for; a page without panes is the only child.</summary>
	private void FitTokens()
	{
		double width = Width;

		if (width <= 0) return;

		if (_visible.Count == 0)
		{
			if (Count > 0 && this[0] is View alone) Narrow.Fit(alone, width);
			if (Heads.Count > 0) Narrow.Fit(Heads[0], width);
			return;
		}

		for (int i = 0; i < _visible.Count && i < _lefts.Length; i++)
		{
			// Up to the next pane, or to the frame's edge (the last one, and the pane above a fold).
			double end = i + 1 < _lefts.Length && _lefts[i + 1] > _lefts[i] ? LeftOf(i + 1) : width;
			Narrow.Fit(_visible[i] is PaneSlot slot ? slot.Dressed : _visible[i], end - LeftOf(i));
			if (i < Heads.Count) Narrow.Fit(Heads[i], Heads.Count == 1 ? width : end - LeftOf(i));
		}
	}

	/// <summary>Rows, columns, cells and hairlines for the visible panes; definitions are replaced only when the shape changes.</summary>
	private void Relayout()
	{
		int count = _visible.Count;

		if (count == 0)
		{
			FitTokens();
			return;
		}

		double width = Width;
		FoldLayout fold = Fold;
		bool tall = IsTabletop;
		bool atFold = count >= 2 && fold.Exists && fold.Vertical && width > fold.Offset + fold.Gap;

		string shape = $"{count} {fold} {(atFold ? Math.Round(width) : 0)}";

		if (shape != _shape)
		{
			_shape = shape;
			BuildShape(count, width, fold, tall, atFold);
		}

		for (int i = 0; i < count && i < _cells.Length; i++)
		{
			(int row, int column, int span) = _cells[i];
			Put(_visible[i], row, column, span);
		}

		Heads = tall ? [_visibleHeads[^1]] : _visibleHeads;

		if (tall) Put(Heads[0], 0, 0, Math.Max(1, count - 1));
		else for (int i = 0; i < count && i < _cells.Length; i++) Put(Heads[i], 0, _cells[i].Column, 1);

		FitTokens();
	}

	/// <summary>Only real changes: an unchanged cell must not invalidate the layout.</summary>
	private static void Put(View view, int row, int column, int span)
	{
		if (Grid.GetRow(view) != row) Grid.SetRow(view, row);
		if (Grid.GetColumn(view) != column) Grid.SetColumn(view, column);
		if (Grid.GetColumnSpan(view) != span) Grid.SetColumnSpan(view, span);
	}

	/// <summary>Definitions, cells, cell positions and hairlines of one shape (pane count, fold, width on a fold).</summary>
	private void BuildShape(int count, double width, FoldLayout fold, bool tall, bool atFold)
	{
		double[] lefts = new double[count];

		var columns = new ColumnDefinitionCollection();
		var rows = new RowDefinitionCollection();
		var cells = new (int Row, int Column, int Span)[count];
		List<(int Row, int Column, bool Horizontal)> lines = [];

		if (tall)
		{
			rows.Add(new RowDefinition(new GridLength(fold.Offset)));
			rows.Add(new RowDefinition(new GridLength(fold.Gap)));
			rows.Add(new RowDefinition(GridLength.Star));

			int below = count - 1;

			for (int i = 0; i < below; i++)
			{
				columns.Add(new ColumnDefinition(GridLength.Star));
				cells[i] = (2, i, 1);
				lefts[i] = (double)i / below;

				lines.Add(i == 0 ? (2, 0, true) : (2, i, false));
			}

			cells[count - 1] = (0, 0, below);
		}
		else if (atFold)
		{
			double first = fold.Offset;
			double second = width - fold.Offset - fold.Gap;

			// The deepest panes on the far side of the fold; each side keeps at least one.
			int right = Math.Min(PaneRules.Region(second), count - 1);
			int left = Math.Min(PaneRules.Region(first), count - right);
			right = count - left;

			for (int i = 0; i < left; i++)
			{
				columns.Add(new ColumnDefinition(new GridLength(first / left)));
				cells[i] = (0, i, 1);
				lefts[i] = first * i / left;

				if (i > 0)
				{
					lines.Add((0, i, false));
				}
			}

			columns.Add(new ColumnDefinition(new GridLength(fold.Gap)));

			for (int i = 0; i < right; i++)
			{
				columns.Add(new ColumnDefinition(GridLength.Star));
				cells[left + i] = (0, left + 1 + i, 1);
				lefts[left + i] = first + fold.Gap + (second * i / right);

				// A fold without width (a flat foldable) gets the hairline; a hinge separates by itself.
				if (i > 0 || fold.Gap < 1)
				{
					lines.Add((0, left + 1 + i, false));
				}
			}
		}
		else
		{
			for (int i = 0; i < count; i++)
			{
				columns.Add(new ColumnDefinition(GridLength.Star));
				cells[i] = (0, i, 1);
				lefts[i] = (double)i / count;

				if (i > 0)
				{
					lines.Add((0, i, false));
				}
			}
		}

		if (rows.Count == 0)
		{
			rows.Add(new RowDefinition(GridLength.Star));
		}

		ColumnDefinitions = columns;
		RowDefinitions = rows;
		_heads.ColumnDefinitions = [.. columns.Select(column => new ColumnDefinition(column.Width))];

		_cells = cells;
		_lefts = lefts;

		// Equal columns are fractions of the width; columns on a fold are absolute (the shape changes with the width there).
		_leftsRelative = !atFold;

		PlaceLines(lines);
	}

	/// <summary>A hairline on the left edge of every pane after the first (or on the top edge of the panes below a fold).</summary>
	private void PlaceLines(List<(int Row, int Column, bool Horizontal)> wanted)
	{
		while (_lines.Count < wanted.Count)
		{
			var line = new BoxView { InputTransparent = true, ZIndex = 2 };
			line.SetDynamicResource(BoxView.ColorProperty, "Outline");
			Add(line);
			_lines.Add(line);
		}

		for (int i = 0; i < _lines.Count; i++)
		{
			BoxView line = _lines[i];

			if (i >= wanted.Count)
			{
				line.IsVisible = false;
				continue;
			}

			(int row, int column, bool horizontal) = wanted[i];

			Grid.SetRow(line, row);
			Grid.SetColumn(line, column);
			Grid.SetColumnSpan(line, horizontal ? Math.Max(1, ColumnDefinitions.Count) : 1);
			line.WidthRequest = horizontal ? -1 : 1;
			line.HeightRequest = horizontal ? 1 : -1;
			line.HorizontalOptions = horizontal ? LayoutOptions.Fill : LayoutOptions.Start;
			line.VerticalOptions = horizontal ? LayoutOptions.Start : LayoutOptions.Fill;
			line.IsVisible = true;
		}
	}
}
