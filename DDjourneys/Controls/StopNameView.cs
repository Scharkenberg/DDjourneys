using DDjourneys.Core.Models;
using DDjourneys.Support;

namespace DDjourneys.Controls;

/// <summary>
/// A stop name with its city/region on a second, smaller and fainter line — the one presentation
/// used for every stop in the app (planner, place search, timeline, headers).
///
/// The second line disappears when there is no city, or when the name already ends with it
/// ("Hauptbahnhof, Dresden"), so rows never keep an empty gap.
/// </summary>
public sealed partial class StopNameView : VerticalStackLayout
{
	public static readonly BindableProperty StopProperty = BindableProperty.Create(nameof(Stop),
		typeof(string), typeof(StopNameView), string.Empty, propertyChanged: OnContentChanged);

	public static readonly BindableProperty PlaceProperty = BindableProperty.Create(nameof(Place),
		typeof(string), typeof(StopNameView), null, propertyChanged: OnContentChanged);

	public static readonly BindableProperty CompactProperty = BindableProperty.Create(nameof(Compact),
		typeof(bool), typeof(StopNameView), false, propertyChanged: OnLookChanged);

	public static readonly BindableProperty MutedProperty = BindableProperty.Create(nameof(Muted),
		typeof(bool), typeof(StopNameView), false, propertyChanged: OnLookChanged);

	public static readonly BindableProperty NameFontSizeProperty =
		BindableProperty.Create(nameof(NameFontSize), typeof(double), typeof(StopNameView), 0d,
			propertyChanged: OnLookChanged);

	/// <summary>
	/// One line each, never wrapped or cut: a long name scrolls sideways (like the chip strips). For start, stop-over
	/// and destination wherever they are a heading or a card endpoint.
	/// </summary>
	public static readonly BindableProperty SingleLineProperty = BindableProperty.Create(nameof(SingleLine),
		typeof(bool), typeof(StopNameView), false,
		propertyChanged: (bindable, _, _) => ((StopNameView)bindable).ApplyLayout());

	public static readonly BindableProperty AlignmentProperty = BindableProperty.Create(nameof(Alignment),
		typeof(TextAlignment), typeof(StopNameView), TextAlignment.Start, propertyChanged: OnLookChanged);

	private readonly Label _name = new() { LineBreakMode = LineBreakMode.WordWrap };

	// Made with the first city: many names have none to show.
	private Label? _place;

	private bool _oneLine;

	// Single line: the NAME alone scrolls; the city stays under it in the view's own width (inside the scroller an
	// end-aligned city stood at the far end of a long name, out of sight).
	private ScrollView? _scroller;

	private bool _tapForwarded;

	/// <summary>
	/// A tap on the scrolling names (Android only: its scroller keeps the touch from the views around it; elsewhere the
	/// tap reaches them by itself). Whoever makes the surroundings tappable forwards it.
	/// </summary>
	public event EventHandler? Tapped;

	public StopNameView()
	{
		Spacing = 1;
		Add(_name);

		ApplyLook();
		Refresh();
	}

	public bool SingleLine
	{
		get => (bool)GetValue(SingleLineProperty);
		set => SetValue(SingleLineProperty, value);
	}

	/// <summary>One line each without a scroller of its own: for a row that scrolls as a whole (<see cref="SearchHeader"/>).</summary>
	internal void UseOneLine()
	{
		_oneLine = true;
		_name.LineBreakMode = LineBreakMode.NoWrap;
		_place?.LineBreakMode = LineBreakMode.NoWrap;
	}

	/// <summary>Set from XAML before the control is on screen, so the lines move into the scroller before any native view exists.</summary>
	private void ApplyLayout()
	{
		if (SingleLine)
		{
			_name.LineBreakMode = LineBreakMode.NoWrap;

			if (_scroller is null)
			{
				Remove(_name);
				_scroller = new ScrollView
				{
					Orientation = ScrollOrientation.Horizontal,
					HorizontalScrollBarVisibility = ScrollBarVisibility.Never,
					Content = _name
				};
				Insert(0, _scroller);
				AlignScroller();
			}

			if (!_tapForwarded)
			{
				_tapForwarded = true;
				var tap = new TapGestureRecognizer();
				tap.Tapped += (_, _) => { Perf.Tap(nameof(StopNameView)); Tapped?.Invoke(this, EventArgs.Empty); };
				_name.GestureRecognizers.Add(tap);
			}
		}
		else
		{
			_name.LineBreakMode = LineBreakMode.WordWrap;

			if (_scroller is { } scroller)
			{
				_scroller = null;
				scroller.Content = null;
				Remove(scroller);
				Insert(0, _name);
			}
		}
	}

	// A short name stands at the side its text is aligned to; a long one fills the width and scrolls.
	private void AlignScroller() =>
		_scroller?.HorizontalOptions = Alignment == TextAlignment.End ? LayoutOptions.End : LayoutOptions.Start;

	/// <summary>
	/// The city line keeps its height when there is no city (a planner row must not grow when a place is picked and
	/// shrink when it is cleared: everything below it jumped). Set from XAML.
	/// </summary>
	public bool ReservePlace
	{
		get;
		set
		{
			field = value;
			_text = null;
			Refresh();
		}
	}

	/// <summary>The city is said elsewhere (a header whose two ends share it): the name still loses it, no line shows it.</summary>
	public bool HidePlace
	{
		get;
		set
		{
			if (field == value) return;

			field = value;
			_text = null;
			Refresh();
		}
	}

	/// <summary>The stop's name.</summary>
	public string Stop { get => (string)GetValue(StopProperty); set => SetValue(StopProperty, value); }

	/// <summary>City, village or region; may be empty.</summary>
	public string? Place { get => (string?)GetValue(PlaceProperty); set => SetValue(PlaceProperty, value); }

	/// <summary>Caption-sized, regular weight name (intermediate stops).</summary>
	public bool Compact { get => (bool)GetValue(CompactProperty); set => SetValue(CompactProperty, value); }

	/// <summary>Placeholder look: the name is drawn in the muted ink (nothing chosen yet).</summary>
	public bool Muted { get => (bool)GetValue(MutedProperty); set => SetValue(MutedProperty, value); }

	/// <summary>Horizontal alignment of both lines.</summary>
	public TextAlignment Alignment
	{
		get => (TextAlignment)GetValue(AlignmentProperty);
		set => SetValue(AlignmentProperty, value);
	}

	/// <summary>Explicit size for the name line; 0 keeps the style's size.</summary>
	public double NameFontSize
	{
		get => (double)GetValue(NameFontSizeProperty);
		set => SetValue(NameFontSizeProperty, value);
	}

	private static void OnContentChanged(BindableObject bindable, object? oldValue, object? newValue) =>
		((StopNameView)bindable).Refresh();

	private static void OnLookChanged(BindableObject bindable, object? oldValue, object? newValue) =>
		((StopNameView)bindable).ApplyLook();

	// What the labels were last set up for. Every property of the view calls in here while a row is built
	// (constructor, then Compact, Alignment, Stop, Place ...): the same look and the same text are not applied
	// four to six times over - each pass re-merged a style and built the text again.
	private (bool Compact, bool Muted, double Size, TextAlignment Alignment)? _look;
	private (string? Stop, string? Place)? _text;

	private void ApplyLook()
	{
		(bool, bool, double, TextAlignment) look = (Compact, Muted, NameFontSize, Alignment);

		if (_look is { } lastLook && lastLook == look) return;

		_look = look;
		_text = null;

		_name.HorizontalTextAlignment = Alignment;
		_place?.HorizontalTextAlignment = Alignment;
		AlignScroller();

		if (Compact)
		{
			_name.StyleClass = ["Caption"];
			// Never RemoveDynamicResource here: MAUI keeps one registration per property, so removing ours
			// would also drop the implicit style's and freeze the font on theme changes.
			_name.SetDynamicResource(Label.FontFamilyProperty, "FontRegular");
		}
		else
		{
			_name.StyleClass = [];
			_name.SetDynamicResource(Label.FontFamilyProperty, "FontSemibold");
		}

		if (NameFontSize > 0)
		{
			_name.FontSize = NameFontSize;
		}
		else
		{
			_name.ClearValue(Label.FontSizeProperty);
		}

		// Compact rows take their colour from the Caption style; everything else is explicit,
		// so a placeholder can be muted without losing the theme.
		_name.SetDynamicResource(Label.TextColorProperty, Muted || Compact ? "InkMuted" : "Ink");

		Refresh();
	}

	private void Refresh()
	{
		(string?, string?) shown = (Stop, Place);

		if (_text is { } lastText && lastText == shown) return;

		_text = shown;

		// One presentation everywhere: the name without its city, the city below it.
		(string name, string? city) = StopLabel.Split(Stop, Place);

		_name.Text = SingleLine || _oneLine ? name : Format.Breakable(name);

		bool hasLine = !HidePlace && (city is not null || ReservePlace);

		if (_place is null)
		{
			if (!hasLine) return;

			_place = new()
			{
				HorizontalTextAlignment = Alignment,
				LineBreakMode = _oneLine ? LineBreakMode.NoWrap : LineBreakMode.TailTruncation,
				StyleClass = ["Faint"]
			};
			Add(_place);
		}

		_place.Text = city ?? " ";
		_place.IsVisible = hasLine;
	}
}
