using DDjourneys.Core.Models;

namespace DDjourneys.Controls;

/// <summary>
/// The searched connection as a page header: "start → destination" (each with its city below, one line that
/// scrolls sideways when it is longer than the space - never wrapped mid-word, never cut) and a caption line (date or
/// search mode). Results and the single connection use it, so both pages start with exactly the same block.
/// </summary>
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
	private readonly Grid _body;
	private readonly Label _subtitle = new() { StyleClass = ["Caption"], LineBreakMode = LineBreakMode.TailTruncation, MaxLines = 2 };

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

		_body = new Grid
		{
			ColumnDefinitions = [new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto)],
			RowDefinitions = [new RowDefinition(GridLength.Auto), new RowDefinition(GridLength.Auto)],
			RowSpacing = 4
		};
		_body.Add(_route);
		_body.SetColumnSpan(_route, 2);
		_body.Add(_subtitle, 0, 1);

		Content = _body;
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

	/// <summary>
	/// A button at the end of the caption line. It reaches a little into the line above, whose text ends higher: the
	/// caption stays where it is without a button, on one line with that of the page beside it.
	/// </summary>
	public View? Side
	{
		get;
		set
		{
			field = value;

			if (value is null) return;

			value.Margin = new Thickness(8, -6, 0, 0);
			value.VerticalOptions = LayoutOptions.Start;
			_body.Add(value, 1, 1);
		}
	}

	/// <summary>Caption under the route: its stopovers. Known with the search, so it never arrives late.</summary>
	public string? Via { get => (string?)GetValue(ViaProperty); set => SetValue(ViaProperty, value); }

	/// <summary>Caption under the route: the day, or the requested time.</summary>
	public string Subtitle
	{
		get => (string)GetValue(SubtitleProperty);
		set => SetValue(SubtitleProperty, value);
	}

	private static void OnChanged(BindableObject bindable, object? oldValue, object? newValue) =>
		((SearchHeader)bindable).Apply();

	private void Apply()
	{
		_from.Stop = From;
		_from.Place = FromPlace;
		_to.Stop = To;
		_to.Place = ToPlace;

		// Both ends in one city: it is said once, in front of the day, not under each name.
		string? fromCity = StopLabel.Split(From, FromPlace).Place;
		string? toCity = StopLabel.Split(To, ToPlace).Place;
		bool same = fromCity is not null && string.Equals(fromCity, toCity, StringComparison.OrdinalIgnoreCase);
		string? shared = same ? fromCity : null;

		_from.HidePlace = shared is not null;
		_to.HidePlace = shared is not null;

		_subtitle.Text = string.Join(" \u00b7 ", new[] { shared, Subtitle, Via }.Where(part => !string.IsNullOrWhiteSpace(part)));
		_subtitle.IsVisible = _subtitle.Text.Length > 0;

		SemanticProperties.SetDescription(_route, string.IsNullOrWhiteSpace(Via) ? $"{From} → {To}" : $"{From} → {To}, {Via}");
	}
}
