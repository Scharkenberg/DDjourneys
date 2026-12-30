using DDjourneys.Controls;
using DDjourneys.Core.Diagnostics;

namespace DDjourneys.Support;

/// <summary>
/// The one frame of every page: the app's own header (Shell's title bar is off) above the page's body, at the same height
/// everywhere. XAML content goes to <see cref="Body"/>, not to <see cref="ContentPage.Content"/>: exchanging the content
/// while MAUI is still announcing it left the body without a parent, so no later theme, text size or density reached it.
/// </summary>
[ContentProperty(nameof(Body))]
public abstract class FramedPage : ContentPage
{
#if IOS
	// One cell: the body fills the page and scrolls on under the header, which lies over it on a layer of its own.
	private readonly Grid _root = new();
	private readonly Border _bar = new() { VerticalOptions = LayoutOptions.Start };
#else
	private readonly Grid _root = new() { RowSpacing = 0, RowDefinitions = [new(GridLength.Auto), new(GridLength.Star)] };
#endif

	protected FramedPage()
	{
		Shell.SetNavBarIsVisible(this, false);
#if IOS
		// Shell hides its title bar on a tab's first opening, by default with an animation: the page slid up under it.
		Shell.SetNavBarVisibilityAnimationEnabled(this, false);
#endif
#if WINDOWS
		// The title bar's back arrow stood beside the header's own: one back arrow, the header's.
		Shell.SetBackButtonBehavior(this, new BackButtonBehavior { IsVisible = false });
#endif

		// Out of the system bars AND above the keyboard: the window itself does not move for it (MainActivity), so the
		// layout that should avoid the keyboard says so itself. The header stays where it is, the body gets shorter.
#if IOS
		// The tab bar floats over the page: the frame keeps the bottom free only for the keyboard, and what scrolls goes on
		// under the bar with the bar's height as its own end (UIKit). Bodies that do not scroll keep off the bar themselves.
		// The top works the same way: the header counts as safe area (HeaderInset).
		_root.SafeAreaEdges = new SafeAreaEdges(SafeAreaRegions.All, SafeAreaRegions.None, SafeAreaRegions.All, SafeAreaRegions.SoftInput);
		_root.SetDynamicResource(BackgroundProperty, Theme.Backdrop);
#elif !ANDROID
		_root.SafeAreaEdges = SafeAreaEdges.All;
#endif

		Header = new PageHeader(this);
		Heads.Add(Header);
#if IOS
		Glass.SetKind(_bar, GlassKind.Bar);
		Heads.VerticalOptions = LayoutOptions.Start;
		_root.Add(_bar);
		_root.Add(Heads);

		// From the first layout on, and again when the header's height or the status bar changes (text size, rotation).
		_root.HandlerChanged += (_, _) =>
		{
			// A pushed page has its arrow on the first frame: Appearing comes later and would push the title aside.
			if (Shell.Current?.Navigation.NavigationStack.Contains(this) == true) Header.CanGoBack = true;

			LayOutHeader();
		};
		_root.Loaded += (_, _) => LayOutHeader();
		_root.SizeChanged += (_, _) =>
		{
			LayOutHeader();
			// While the screen turns the window may still name the insets of before.
			Dispatcher.Dispatch(LayOutHeader);
		};
		Heads.SizeChanged += (_, _) => LayOutHeader();
#else
		_root.Add(Heads, 0, 0);
#endif
		Content = _root;

#if ANDROID
		// Out of the system bars; above the keyboard only the page being typed on (AvoidKeyboard).
		_root.SafeAreaEdges = Platforms.Android.NativeStyling.OffTheBars;

		// A page of its own (a lent page's frame hangs in its pane, below the top of the window).
		_root.HandlerChanged += (_, _) =>
		{
			if (_root.Parent == this) Platforms.Android.FirstFrame.KeepOffTheBars(_root);
		};
#endif

		Appearing += (_, _) => Header.CanGoBack = HasWayBack;

		PageTeardown.Track(this);
	}

#if ANDROID
	private static WeakReference<FramedPage>? _typedOn;

	/// <summary>
	/// The page around a field that got the focus keeps above the keyboard, no other one does: the pages of the other tabs
	/// stay in the window and were all laid out again for every keyboard. The value is read when the keyboard comes and
	/// lays nothing out by itself (<see cref="Platforms.Android.NativeStyling"/>).
	/// </summary>
	internal static void AvoidKeyboard(Element field)
	{
		Element? page = field;

		while (page is not (null or FramedPage)) page = page.Parent;

		if (page is not FramedPage typed) return;

		if (_typedOn?.TryGetTarget(out FramedPage? before) == true)
		{
			if (before == typed) return;

			before._root.SafeAreaEdges = Platforms.Android.NativeStyling.OffTheBars;
		}

		_typedOn = new(typed);
		typed._root.SafeAreaEdges = SafeAreaEdges.All;
	}
#endif

	/// <summary>
	/// The page has left the shell without being told: it stood under the page on top when the stack was unwound at once
	/// (back to the start, a link that opens a page anew), and only the page on top hears <c>OnNavigatedFrom</c>. By
	/// default its view model is disposed (see <see cref="PageTeardown.Sweep"/>).
	/// </summary>
	protected internal virtual void OnLeftUnseen()
	{
		if (BindingContext is DisposableViewModel viewModel) viewModel.Dispose();
	}

	/// <summary>What the page shows under its header. Set once, by the XAML, before there are native views.</summary>
	public View? Body
	{
		get;
		set
		{
			field = value;
			if (value is not null) Place(value);
		}
	}

	protected PageHeader Header { get; }

	/// <summary>The one title row: the page's header, and beside it those of the pages shown beside this one (<see cref="PanePage"/>).</summary>
	private protected Grid Heads { get; } = new() { SafeAreaEdges = SafeAreaEdges.None };

	/// <summary>What the header calls the page: the title, or what has scrolled out of sight (<see cref="Say"/>).</summary>
	public string Heading => _said ?? Title ?? string.Empty;

	private string? _said;

	/// <summary>Words in place of the title, or the title again (null).</summary>
	protected void Say(string? text)
	{
		if (_said == text) return;

		_said = text;
		OnPropertyChanged(nameof(Heading));
	}

	protected override void OnPropertyChanged([System.Runtime.CompilerServices.CallerMemberName] string? propertyName = null)
	{
		base.OnPropertyChanged(propertyName);

		if (propertyName == nameof(Title)) OnPropertyChanged(nameof(Heading));
	}

	/// <summary>Whether the header shows its back arrow.</summary>
	protected virtual bool HasWayBack => Shell.Current?.Navigation.NavigationStack.Count > 1;

	/// <summary>The view under the header: the body, or the frame that holds it (what a page change fades in).</summary>
	internal View? Stage { get; private set; }

	/// <summary>Puts a view under the header.</summary>
	protected virtual void Place(View body)
	{
		Stage = body;
#if IOS
		_root.Insert(0, body);
#else
		_root.Add(body, 0, 1);
#endif
	}

#if IOS
	private long _countedFrom;
	private int _passes;

	/// <summary>The header that stands at the window's leading edge.</summary>
	private protected virtual View LeadingHead => Header;

	/// <summary>Headers, bar and inset for the present size; writes only what changed.</summary>
	internal void LayOutHeader()
	{
		if (_root.Handler is null) return;

		CountPasses();

		UIKit.UIEdgeInsets window = Platforms.iOS.HeaderInset.OfWindow(_root);
		double status = window.Top;
		double height = Heads.Height > 0 ? Heads.Height : Math.Max(0, Header.MinimumHeightRequest);
		double buttons = Platforms.iOS.HeaderInset.OfWindowButtons(_root);
		var place = new Thickness(0, status, 0, 0);

		if (Heads.Margin != place) Heads.Margin = place;

		foreach (View head in Heads.Children.Cast<View>())
		{
			double left = ReferenceEquals(head, LeadingHead) ? buttons : 0;

			if (head.Margin.Left != left) head.Margin = new Thickness(left, 0, 0, 0);
		}

		if (_bar.HeightRequest != status + height) _bar.HeightRequest = status + height;

		// Sideways the frame keeps off the notch; the bar runs from edge to edge all the same.
		var edges = new Thickness(-window.Left, 0, -window.Right, 0);

		if (_bar.Margin != edges) _bar.Margin = edges;

		Platforms.iOS.HeaderInset.Set(this, height);
	}

	/// <summary>A layout that never settles hangs the app: the log names the page and its sizes (once per second).</summary>
	private void CountPasses()
	{
		long now = Environment.TickCount64;

		if (now - _countedFrom > 1000) (_countedFrom, _passes) = (now, 0);

		if (++_passes == 50)
		{
			DiagnosticLog.Write($"[UI] {GetType().Name} does not settle: page {Width:F0}x{Height:F0}, header {Heads.Height:F1}, margin {Heads.Margin.Top:F1}");
		}
	}
#endif
}
