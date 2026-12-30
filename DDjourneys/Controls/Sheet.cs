using CommunityToolkit.Maui;
using DDjourneys.Support;

namespace DDjourneys.Controls;

/// <summary>
/// A popup sheet in the app's own terms: a <see cref="RowCard"/> with the sheet radius, headed by an accent icon tile,
/// a title and a line under it; the XAML children are the rows below the header (hairlines between visible rows).
/// The card is translucent where a window material is on, so it sits on an opaque layer of the page colour instead of
/// on the dimmed page behind the popup. Shown with <see cref="Options"/>.
/// </summary>
[ContentProperty(nameof(Rows))]
public partial class Sheet : ContentView
{
	public static readonly BindableProperty GlyphProperty = BindableProperty.Create(nameof(Glyph), typeof(IconGlyph),
		typeof(Sheet), IconGlyph.Share, propertyChanged: (sheet, _, value) => ((Sheet)sheet)._icon.Glyph = (IconGlyph)value);

	public static readonly BindableProperty TitleProperty = BindableProperty.Create(nameof(Title), typeof(string),
		typeof(Sheet), string.Empty, propertyChanged: (sheet, _, value) => ((Sheet)sheet)._title.Text = (string?)value);

	public static readonly BindableProperty SubtitleProperty = BindableProperty.Create(nameof(Subtitle), typeof(string),
		typeof(Sheet), string.Empty, propertyChanged: (sheet, _, value) => ((Sheet)sheet).Say((string?)value));

	private readonly Icon _icon = new() { Glyph = IconGlyph.Share, Size = 22, HorizontalOptions = LayoutOptions.Center, VerticalOptions = LayoutOptions.Center };
	private readonly Label _title = new() { StyleClass = ["Subtitle"] };
	private readonly Label _subtitle = new() { StyleClass = ["Caption"], LineBreakMode = LineBreakMode.WordWrap, IsVisible = false };
	private readonly RowCard _card = new() { VerticalOptions = LayoutOptions.Start };
	private readonly Border _layer;

	public Sheet()
	{
		_icon.SetDynamicResource(Icon.ColorProperty, "Accent");

		Border tile = new() { StrokeThickness = 0, VerticalOptions = LayoutOptions.Center, StrokeShape = Corners.ControlShape, Content = _icon };
		tile.SetDynamicResource(BackgroundColorProperty, "AccentSoft");
		Dense.SetMinHeight(tile, 40);
		Dense.SetMinWidth(tile, 40);

		VerticalStackLayout text = new() { Spacing = 2, VerticalOptions = LayoutOptions.Center, Children = { _title, _subtitle } };
		Grid header = new() { ColumnDefinitions = [new(GridLength.Auto), new(GridLength.Star)], Children = { tile, text } };
		Grid.SetColumn(text, 1);
		header.SetDynamicResource(Grid.ColumnSpacingProperty, "SpaceM");
		Dense.SetPadding(header, new Thickness(12));

		_card.StrokeShape = Corners.SheetShape;
		_card.Rows.Add(header);

		_layer = new()
		{
			Padding = 0,
			StrokeThickness = 0,
			MaximumWidthRequest = 480,
			HorizontalOptions = LayoutOptions.Center,
			VerticalOptions = LayoutOptions.Center,
			StrokeShape = Corners.SheetShape,
			// A window lower than the sheet (split screen, a phone on its side): its rows scroll. Neither the scroller nor the
			// card may fill, or every sheet is as tall as the window.
			Content = new ScrollView { SafeAreaEdges = SafeAreaEdges.None, VerticalOptions = LayoutOptions.Center, Content = _card }
		};

		BackgroundColor = Colors.Transparent;
		Content = new Grid { Padding = 16, Children = { _layer } };
#if IOS
		// The sheet is one piece of glass; its card is only the rows on it.
		Glass.SetKind(_layer, GlassKind.Sheet);
		_card.SetDynamicResource(BackgroundColorProperty, "Clear");
		_card.StrokeThickness = 0;
#else
		Theme.PaintSheetBase(this, _layer);
#endif
	}

	/// <summary>Gives the sheet a width of its own (its rim of 16 a side included) instead of the width of its content.</summary>
	protected void Widen(double width)
	{
		WidthRequest = width;
		_layer.HorizontalOptions = LayoutOptions.Fill;
	}

	public IconGlyph Glyph { get => (IconGlyph)GetValue(GlyphProperty); set => SetValue(GlyphProperty, value); }

	public string Title { get => (string)GetValue(TitleProperty); set => SetValue(TitleProperty, value); }

	public string Subtitle { get => (string)GetValue(SubtitleProperty); set => SetValue(SubtitleProperty, value); }

	/// <summary>The line under the title; without one the title stands alone in the middle.</summary>
	private void Say(string? text)
	{
		_subtitle.Text = text;
		_subtitle.IsVisible = !string.IsNullOrEmpty(text);
	}

	/// <summary>The rows under the header.</summary>
	public IList<View> Rows => _card.Rows;

	/// <summary>How every sheet is shown: dimmed page, dismissed by a tap outside; the sheet draws its own shape and surface.</summary>
	public static PopupOptions Options() => new()
	{
		CanBeDismissedByTappingOutsideOfPopup = true,
#if IOS
		// Glass shows what lies behind it: a dark page would make a dark sheet.
		PageOverlayColor = Colors.Black.WithAlpha(0.2f),
#else
		PageOverlayColor = Colors.Black.WithAlpha(0.45f),
#endif
		Shape = null,
		Shadow = null
	};
}
