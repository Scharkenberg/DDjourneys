using DDjourneys.Core.Models;

namespace DDjourneys.Controls;

/// <summary>
/// The searched connection as a page header: "start → destination" (each with its city below, one line that
/// scrolls sideways when it is longer than the space - never wrapped mid-word, never cut), a caption line (date or
/// search mode) and the page's icon buttons on the right (the content, right-most last). Results and the single
/// connection use it, so both pages start with exactly the same block.
/// </summary>
[ContentProperty(nameof(Actions))]
public sealed partial class SearchHeader : ContentView
{
	public static readonly BindableProperty FromProperty = BindableProperty.Create(nameof(From),
		typeof(string), typeof(SearchHeader), string.Empty, propertyChanged: OnChanged);

	public static readonly BindableProperty FromPlaceProperty = BindableProperty.Create(nameof(FromPlace),
		typeof(string), typeof(SearchHeader), null, propertyChanged: OnChanged);

	public static readonly BindableProperty ToProperty = BindableProperty.Create(nameof(To), typeof(string),
		typeof(SearchHeader), string.Empty, propertyChanged: OnChanged);

	public static readonly BindableProperty ToPlaceProperty = BindableProperty.Create(nameof(ToPlace),
		typeof(string), typeof(SearchHeader), null, propertyChanged: OnChanged);

	public static readonly BindableProperty SubtitleProperty = BindableProperty.Create(nameof(Subtitle),
		typeof(string), typeof(SearchHeader), string.Empty, propertyChanged: OnChanged);

	public static readonly BindableProperty ViaProperty = BindableProperty.Create(nameof(Via),
		typeof(string), typeof(SearchHeader), null, propertyChanged: OnChanged);

	private readonly StopNameView _from = new();
	private readonly StopNameView _to = new();
#if IOS
	// A line of text is lower here than on the other platforms: the arrow's middle is the names' middle.
	private const double ArrowTop = 1;
#else
	private const double ArrowTop = 4;
#endif

	private readonly Icon _arrow =
		new() { Glyph = IconGlyph.ArrowRight, Size = 18, Margin = new(8, ArrowTop, 8, 0), VerticalOptions = LayoutOptions.Start };
	private readonly ScrollView _route;
	private readonly Label _via = new() { StyleClass = ["Caption"], LineBreakMode = LineBreakMode.TailTruncation, MaxLines = 2 };
	private readonly Label _subtitle = new() { StyleClass = ["Caption"] };
	private readonly HorizontalStackLayout _actions = new() { Spacing = 0, VerticalOptions = LayoutOptions.Start };

	public SearchHeader()
	{
		_from.UseOneLine();
		_to.UseOneLine();
		_arrow.SetDynamicResource(Icon.ColorProperty, "InkMuted");

		// The size of the two stop names on every page that shows the searched connection; the cities stay small.
		_from.SetDynamicResource(StopNameView.NameFontSizeProperty, "FontSubtitle");
		_to.SetDynamicResource(StopNameView.NameFontSizeProperty, "FontSubtitle");

		_route =
			new ScrollView
			{
				Orientation = ScrollOrientation.Horizontal,
				HorizontalScrollBarVisibility = ScrollBarVisibility.Never,
				Content = new HorizontalStackLayout { Spacing = 0, Children = { _from, _arrow, _to } }
			};

		var grid = new Grid { ColumnDefinitions = [new(GridLength.Star), new(GridLength.Auto)], ColumnSpacing = 8 };
		grid.Add(
			new VerticalStackLayout { Spacing = 4, VerticalOptions = LayoutOptions.Center, Children = { _route, _via, _subtitle } });
		grid.Add(_actions, 1);

		Content = grid;
		Apply();
	}

	public string From { get => (string)GetValue(FromProperty); set => SetValue(FromProperty, value); }

	public string? FromPlace
	{
		get => (string?)GetValue(FromPlaceProperty);
		set => SetValue(FromPlaceProperty, value);
	}

	public string To { get => (string)GetValue(ToProperty); set => SetValue(ToProperty, value); }

	public string? ToPlace
	{
		get => (string?)GetValue(ToPlaceProperty);
		set => SetValue(ToPlaceProperty, value);
	}

	/// <summary>Caption under the route: its stopovers. Known with the search, so it never arrives late.</summary>
	public string? Via { get => (string?)GetValue(ViaProperty); set => SetValue(ViaProperty, value); }

	/// <summary>Caption under the route: the day, or the requested time.</summary>
	public string Subtitle
	{
		get => (string)GetValue(SubtitleProperty);
		set => SetValue(SubtitleProperty, value);
	}

	/// <summary>The icon buttons on the right, in order (the page's main action right-most).</summary>
	public IList<IView> Actions => _actions.Children;

	private static void OnChanged(BindableObject bindable, object? oldValue, object? newValue) =>
		((SearchHeader)bindable).Apply();

	private void Apply()
	{
		_from.Stop = From;
		_from.Place = FromPlace;
		_to.Stop = To;
		_to.Place = ToPlace;
		_via.Text = Via;
		_via.IsVisible = !string.IsNullOrWhiteSpace(Via);

		// Both ends in one city: it is said once, in front of the day, not under each name.
		string? fromCity = StopLabel.Split(From, FromPlace).Place;
		string? toCity = StopLabel.Split(To, ToPlace).Place;
		bool same = fromCity is not null && string.Equals(fromCity, toCity, StringComparison.OrdinalIgnoreCase);
		string? shared = same ? fromCity : null;

		_from.HidePlace = shared is not null;
		_to.HidePlace = shared is not null;

		_subtitle.Text =
			shared is null ? Subtitle : string.IsNullOrWhiteSpace(Subtitle) ? shared : $"{shared} \u00b7 {Subtitle}";
		_subtitle.IsVisible = !string.IsNullOrWhiteSpace(_subtitle.Text);

		SemanticProperties.SetDescription(_route, _via.IsVisible ? $"{From} → {To}, {Via}" : $"{From} → {To}");
	}
}
