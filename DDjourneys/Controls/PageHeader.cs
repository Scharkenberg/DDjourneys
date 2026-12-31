using DDjourneys.Core.Diagnostics;
using DDjourneys.Localization;
using DDjourneys.Support;

namespace DDjourneys.Controls;

/// <summary>
/// The one page header: a back arrow (when there is somewhere to go back to), the page's title, the page's own actions
/// and, beside other pages, a cross that closes it. Shell's title bar is off on every page and every page wears this
/// header at the same height, so no page change moves content up or down (a title bar on some pages and not on others moved everything by its height).
/// </summary>
public sealed partial class PageHeader : Grid
{
	private readonly IconButton _back;
	private readonly Label _title;
	private readonly View _bar;
	private readonly IconButton _close = new() { Glyph = IconGlyph.Close, IsVisible = false };
	private readonly HorizontalStackLayout _actions = new() { Spacing = 0, VerticalOptions = LayoutOptions.Center };

	public PageHeader(FramedPage page)
	{
		ColumnDefinitions = [new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto), new(GridLength.Auto)];
		ColumnSpacing = 0;
		// The row of the headers keeps off the bars.
		SafeAreaEdges = SafeAreaEdges.None;
		// One bar height on every page (a row's height, scaled by density and text size); everything in it is centred
		// in that height, so the title sits balanced between the status bar and the content.
		SetDynamicResource(PaddingProperty, "PadHeader");
		Dense.SetMinHeight(this, 52);

		_back = new IconButton { Glyph = IconGlyph.ArrowLeft, IsVisible = false };
		_back.SetBinding(SemanticProperties.DescriptionProperty, static (LocalizationService l) => l.CurrentStrings.Common.Back, source: LocalizationService.Current);
		_back.Clicked += async (_, _) =>
		{
			try
			{
				await (Back ?? PopAsync)();
			}
			catch (Exception ex) { DiagnosticLog.Write($"[Page] back failed: {ex.Message}"); }
		};

		_close.SetBinding(SemanticProperties.DescriptionProperty, static (LocalizationService l) => l.CurrentStrings.Common.Close, source: LocalizationService.Current);
		_close.Clicked += (_, _) => Close?.Invoke();

#if IOS
		// Glass, as the system's own bar buttons: arrow and cross a round one, the page's actions one with round ends.
		// A layout keeps off the safe area by itself, and on iOS the header's own height counts as that (HeaderInset): a layout
		// among the actions grew with the header and the header with it, until it filled the page.
		_actions.SafeAreaEdges = SafeAreaEdges.None;
		_actions.ChildAdded += (_, e) => (e.Element as Layout)?.SafeAreaEdges = SafeAreaEdges.None;

		_back.StrokeShape = Corners.RoundShape;
		Glass.SetKind(_back, GlassKind.Control);
		_close.StrokeShape = Corners.RoundShape;
		Glass.SetKind(_close, GlassKind.Control);

		Border bar = new() { Padding = 0, StrokeShape = Corners.RoundShape, VerticalOptions = LayoutOptions.Center, Content = _actions };
		Glass.SetKind(bar, GlassKind.Control);
		_bar = bar;
#else
		_bar = _actions;
#endif

		// Title size (not Headline): a 28 dp headline crowded the bar. The text is centred in the full bar height
		// (VerticalTextAlignment), not the label in it, so the font's own ascent and descent cannot tip it up or down.
		_title =
			new Label
			{
				LineBreakMode = LineBreakMode.TailTruncation,
				MaxLines = 1,
				VerticalOptions = LayoutOptions.Fill,
				VerticalTextAlignment = TextAlignment.Center,
				Margin = TitleAlone,
				StyleClass = ["Title"]
			};
		SemanticProperties.SetHeadingLevel(_title, SemanticHeadingLevel.Level1);
#if IOS
		// The title row lies at the top of its page (FramedPage), it does not fill a cell: a grid like that leaves its row as
		// low as the content (GridLayoutManager.PrepareForArrange), and the title stood at the bar's top. It holds the row open.
		_title.SetBinding(MinimumHeightRequestProperty, static (PageHeader h) => h.MinimumHeightRequest, source: this);
		// At a large text size a long title gets smaller before it is cut.
		_title.HandlerChanged += (_, _) =>
		{
			if (_title.Handler?.PlatformView is not UIKit.UILabel words) return;

			words.AdjustsFontSizeToFitWidth = true;
			words.MinimumScaleFactor = 0.7f;
		};
#endif
		_title.SetBinding(Label.TextProperty, static (FramedPage p) => p.Heading, source: page);

#if IOS
		// The glass itself ends at the content's edge, as the system's bar buttons do: the bar's padding is 8 short of it.
		_back.Margin = new Thickness(8, 0, 0, 0);
		_bar.Margin = _close.Margin = new Thickness(0, 0, 8, 0);
#else
		// The bar's padding lines the icons up at the normal size; larger targets and glyphs move out by what they stand
		// further in, so the arrow and the last action stay on the content's edge at every text size and density.
		Align();
		_back.SizeChanged += (_, _) => Align();
		_actions.SizeChanged += (_, _) => Align();
		_close.SizeChanged += (_, _) => Align();
#endif

		this.Add(_back, 0);
		this.Add(_title, 1);
		this.Add(_bar, 2);
		this.Add(_close, 3);
	}

#if !IOS
	private void Align()
	{
		double further = Math.Max(0, Dense.IconInset - 9);

		var last = new Thickness(0, 0, -further, 0);

		_back.Margin = new Thickness(-further, 0, 0, 0);
		_bar.Margin = _close.IsVisible ? Thickness.Zero : last;
		_close.Margin = last;
	}
#endif

	// Without the arrow the title starts at the content's edge (the bar's padding is 8 dp short of it for the icons).
	private static readonly Thickness TitleAlone = new(8, 0, 4, 0);
#if IOS
	private static readonly Thickness TitleAfterBack = new(10, 0, 8, 0);
#else
	private static readonly Thickness TitleAfterBack = new(4, 0, 4, 0);
#endif

	/// <summary>Whether the back arrow shows.</summary>
	public bool CanGoBack
	{
		get => _back.IsVisible;
		set
		{
			_back.IsVisible = value;
			_title.Margin = value ? TitleAfterBack : TitleAlone;
		}
	}

	/// <summary>What the back arrow does; by default one step back in the Shell stack.</summary>
	public Func<Task>? Back { get; set; }

	/// <summary>What the cross does; null shows none.</summary>
	public Action? Close
	{
		get;
		set
		{
			field = value;
			_close.IsVisible = value is not null;
#if !IOS
			Align();
#endif
		}
	}

	/// <summary>A pane that has just opened is not read by itself: the screen reader goes to its title.</summary>
	internal void Announce() => Dispatcher.DispatchDelayed(TimeSpan.FromMilliseconds(300), () =>
	{
#if WINDOWS
		// A text takes no focus there.
		SemanticScreenReader.Announce(_title.Text);
#else
		if (_title.IsLoaded && IsVisible) _title.SetSemanticFocus();
		else SemanticScreenReader.Announce(_title.Text);
#endif
	});

	/// <summary>
	/// What one types into, in place of the title: without a frame, and its height does not count, so that this row stays
	/// as high as on the page beside it (Android's field is a little higher than the bar).
	/// </summary>
	internal void Take(Border field)
	{
		_title.Opacity = 0;

		field.StrokeThickness = 0;
		field.Background = null;
		field.BackgroundColor = Colors.Transparent;
		field.Padding = 0;
		field.Margin = new Thickness(8, -8, 8, -8);
		field.VerticalOptions = LayoutOptions.Center;

		this.Add(field, 1);
	}

	/// <summary>The page's own buttons, right of the title.</summary>
	public IList<IView> Actions => _actions.Children;

	private static Task PopAsync() => Shell.Current is { } shell ? shell.GoToAsync("..") : Task.CompletedTask;
}
