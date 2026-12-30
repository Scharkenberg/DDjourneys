using DDjourneys.Core.Models;
using DDjourneys.Support;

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
	private readonly Label _subtitle = new() { StyleClass = ["Caption"], LineBreakMode = LineBreakMode.TailTruncation, MaxLines = 2, VerticalTextAlignment = TextAlignment.Center };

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
		_body.Add(_subtitle, 0, 1);

		Content = _body;
		Narrow.WhenSlim(this, slim =>
		{
			_slim = slim;
			// The second line is as high as the button, on a page without one too: what follows the header starts at one
			// height on both. A button that reaches out of the header is cut there by the list.
			_body.RowSpacing = slim ? 0 : 4;
			Dense.SetMinHeight(_subtitle, slim ? 36 : 0);
			Grid.SetColumnSpan(_route, slim ? 2 : 1);
			PlaceSide();
		});
		Apply();
	}

	private bool _slim;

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
	/// A button beside the two lines, in the middle of their height; on an ordinary phone beside the second one, the names
	/// need the width. Its own height does not count: what follows the header starts where it does on a page without a button.
	/// </summary>
	public View? Side
	{
		get;
		set
		{
			field = value;

			if (value is null) return;

			value.VerticalOptions = LayoutOptions.Center;
			_body.Add(value, 1);
			PlaceSide();
		}
	}

	private void PlaceSide()
	{
		if (Side is not { } side) return;

		side.Margin = _slim ? new Thickness(8, 0, 0, 0) : new Thickness(8, -6, 0, -6);
		Grid.SetRow(side, _slim ? 1 : 0);
		Grid.SetRowSpan(side, _slim ? 1 : 2);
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
