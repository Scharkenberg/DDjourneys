using DDjourneys.Controls;
using DDjourneys.Localization;

namespace DDjourneys.Support;

/// <summary>
/// One lent page inside its host (<see cref="PanePage"/>): a slim header (the page's title and a close button on the
/// right-most pane) above the page's content. The content keeps the page's view model. Back (the host's
/// header arrow, Android back) and close both close the right-most pane.
/// </summary>
internal sealed partial class PaneSlot : Grid
{
	private readonly Label _title;
	private readonly IconButton _close;
	private readonly Grid _header;
	private readonly BoxView _line = new() { StyleClass = ["Divider"] };
	private View? _content;

	public PaneSlot(PanePage page, View? content, Action close)
	{
		Page = page;
		_content = content;

		// The content no longer inherits the view model from its page.
		BindingContext = page.BindingContext;
#if IOS
		// A pane has a header of its own, which stands below the page's.
		SafeAreaEdges = new SafeAreaEdges(SafeAreaRegions.None, SafeAreaRegions.Container, SafeAreaRegions.None, SafeAreaRegions.None);
#else
		SafeAreaEdges = SafeAreaEdges.None;
#endif
		RowSpacing = 0;
		RowDefinitions.Add(new RowDefinition(GridLength.Auto));
		RowDefinitions.Add(new RowDefinition(GridLength.Auto));
		RowDefinitions.Add(new RowDefinition(GridLength.Star));

		_title =
			new Label
			{
				VerticalOptions = LayoutOptions.Center,
				LineBreakMode = LineBreakMode.TailTruncation,
				MaxLines = 1,
				Margin = new Thickness(8, 0, 0, 0),
				StyleClass = ["Subtitle"]
			};
		SemanticProperties.SetHeadingLevel(_title, SemanticHeadingLevel.Level1);
		_title.SetBinding(Label.TextProperty, static (FramedPage p) => p.Heading, source: page);

		_close =
			new IconButton
			{
				Glyph = IconGlyph.Close,
				TargetSize = 36,
				Command = new Command(close),
				IsVisible = false
			};

		_header =
			new Grid
			{
				ColumnSpacing = 4,
				SafeAreaEdges = SafeAreaEdges.None
			};
		// Title and cross on the content's edges, as in the page header.
		_header.SetDynamicResource(PaddingProperty, "PadHeader");
		_header.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
		_header.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
		// One height for every pane header, with or without the close button; it grows with density and text size.
		Dense.SetMinHeight(_header, 52);
		_header.Add(_title, 0);
		_header.Add(_close, 1);

		this.Add(_header, 0, 0);
		this.Add(_line, 0, 1);

		if (content is not null)
		{
			this.Add(content, 0, 2);
		}

		// The slot hangs outside its page, which is no longer an ancestor of the content: it hears theme changes itself.
		// Page and slot were just made, with the colours of this moment.
		Theme.Track(this);
		Theme.Born(this);
	}

	public PanePage Page { get; }

	/// <summary><paramref name="close"/>: the close button (right-most pane).</summary>
	public void SetNavigation(bool close)
	{
		_close.IsVisible = close;
		SemanticProperties.SetDescription(_close, LocalizationService.Current.CurrentStrings.Common.Close);
	}

	/// <summary>A new pane is not read by itself: the screen reader goes to its title (a search goes to its field).</summary>
	public void Announce()
	{
		if (!SystemAccessibility.ScreenReader || Page is Pages.PlaceSearchPage) return;

		Dispatcher.DispatchDelayed(TimeSpan.FromMilliseconds(300), () =>
		{
#if WINDOWS
			// A text takes no focus there.
			SemanticScreenReader.Announce(Page.Heading);
#else
			if (_title.IsLoaded && _header.IsVisible) _title.SetSemanticFocus();
			else SemanticScreenReader.Announce(Page.Heading);
#endif
		});
	}

	/// <summary>A low window (a phone turned sideways) has no room for a title row per pane: the page's header names the pane in front and its arrow closes it.</summary>
	public void SetLow(bool low)
	{
		_header.IsVisible = !low;
		_line.IsVisible = !low;
	}

	/// <summary>Lets go of the page: unsubscribes and hands the content back (it goes home to its page or is dropped).</summary>
	public View? Detach()
	{
		_title.RemoveBinding(Label.TextProperty);

		View? content = _content;
		_content = null;

		if (content is not null)
		{
			Remove(content);
			content.BindingContext = null;
		}

		return content;
	}
}
