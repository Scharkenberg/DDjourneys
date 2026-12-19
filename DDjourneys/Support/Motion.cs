using DDjourneys.Core.Diagnostics;
using System.Runtime.CompilerServices;

namespace DDjourneys.Support;

/// <summary>
/// Central switch and helpers for animations. Every animation in the app goes through here,
/// so the "Animations" setting, cancellation and failures are handled in exactly one place.
/// Rules: never block interaction, never leave a view invisible, never throw.
/// <para>
/// Most motion is declared, not coded: the global styles (Controls.xaml) set <c>Motion.Enter</c>,
/// <c>Motion.OnShow</c> and <c>Motion.Pulse</c> on cards, buttons, labels and dividers, so everything that appears,
/// is shown later or changes its value moves. Curves are the Material 3 easing tokens (<see cref="Curves"/>).
/// </para>
/// </summary>
public static class Motion
{
	private const int CascadeCap = 5;

	private static readonly object Marker = new();
	private static readonly ConditionalWeakTable<Page, object> Entered = [];

	/// <summary>Views that are being animated in right now: a second entrance on the same view is skipped.</summary>
	private static readonly ConditionalWeakTable<VisualElement, object> Playing = [];

	/// <summary>Views whose entrance has played (once per instance, so recycled list cells do not replay it).</summary>
	private static readonly ConditionalWeakTable<VisualElement, object> Seen = [];

	private static readonly ConditionalWeakTable<VisualElement, object> Breathing = [];
	private static readonly ConditionalWeakTable<VisualElement, Quiet> Quiets = [];
	private static readonly ConditionalWeakTable<ItemsView, Quiet> Lists = [];

	/// <summary>The app setting, and the OS: "remove animations" always wins.</summary>
	private static bool _settingOn = true;

	public static bool Enabled
	{
		get;
		private set
		{
			if (field == value) return;

			field = value;
			DiagnosticLog.Write($"[Motion] animations {(value ? "on" : "off")} (setting {_settingOn}, system remove-animations {SystemAccessibility.ReduceMotion})");

			// Whoever waits for animations to come back is woken now instead of polling.
			Interlocked.Exchange(ref _enabledSignal, NewSignal()).TrySetResult();
		}
	} = true;

	private static TaskCompletionSource _enabledSignal = NewSignal();

	private static TaskCompletionSource NewSignal() =>
		new(TaskCreationOptions.RunContinuationsAsynchronously);

	/// <summary>
	/// Waits until a looping animation may have a reason to run again: animations were switched on, the view was
	/// shown, hidden, loaded or unloaded, the shell navigated (its page may be in front again) - or half a minute
	/// passed, so a view that went away quietly is not held for ever. No polling: a hidden skeleton or "in progress"
	/// label used to wake the app every 1.5 s for as long as its page existed, in the background too.
	/// </summary>
	internal static async Task WaitUntilWorthAnimatingAsync(VisualElement view)
	{
		var wake = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		Shell? shell = Shell.Current;

		void Woke(object? sender, EventArgs e) => wake.TrySetResult();

		void Changed(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
		{
			if (e.PropertyName == VisualElement.IsVisibleProperty.PropertyName)
			{
				wake.TrySetResult();
			}
		}

		view.PropertyChanged += Changed;

		// Never Loaded: MAUI calls a new Loaded subscriber AT ONCE on a view whose Loaded was raised before
		// (VisualElement.Loaded's add accessor goes by its own flag, which can differ from IsLoaded - a collapsed
		// label on Windows), which ended this wait before it began and let the caller's loop spin on the UI thread
		// (results page, then journey page frozen). A view that comes back is seen through the shell's navigation.
		view.Unloaded += Woke;
		shell?.Navigated += Woke;
		AppVisibility.Changed += Woke;

		try
		{
			await Task.WhenAny(wake.Task, _enabledSignal.Task, Task.Delay(TimeSpan.FromSeconds(30)));
		}
		finally
		{
			view.PropertyChanged -= Changed;
			view.Unloaded -= Woke;
			shell?.Navigated -= Woke;
			AppVisibility.Changed -= Woke;
		}

		// Whatever woke it: the caller's loop always gives the UI thread back before it looks again.
		await Task.Delay(250);
	}

	/// <summary>False for a view that is hidden, not loaded, or on a page that is not the one the user sees.</summary>
	internal static bool IsShowing(VisualElement view)
	{
		if (!view.IsVisible || !view.IsLoaded || !AppVisibility.IsShown) return false;

		Element? parent = view;

		while (parent is not null and not Page)
		{
			parent = parent.Parent;
		}

		return parent is not Page page
			|| Shell.Current is not { } shell
			|| ReferenceEquals(shell.CurrentPage, page);
	}

	public static void Bind(AppSettings settings)
	{
		void Apply()
		{
			_settingOn = settings.Animations;
			Enabled = settings.Animations && !SystemAccessibility.ReduceMotion;
		}

		Apply();

		settings.Changed += (_, name) =>
		{
			if (name == nameof(AppSettings.Animations))
			{
				Apply();
			}
		};

		SystemAccessibility.Changed += (_, _) => Apply();
	}

	// ---------------------------------------------------------------- attached properties

	/// <summary>
	/// Press and hover feedback for anything tappable: <c>support:Motion.Feedback="True"</c>. A tap gives a short
	/// press-in and a springy release; the mouse pointer (Windows) lifts the element a little while it is over it.
	/// Never replaces the element's own recognizers.
	/// </summary>
	public static readonly BindableProperty FeedbackProperty =
		BindableProperty.CreateAttached("Feedback", typeof(bool), typeof(Motion), false, propertyChanged: OnFeedbackChanged);

	/// <summary>The element fades in when it first loads. Set by the Card and Section styles.</summary>
	public static readonly BindableProperty EnterProperty =
		BindableProperty.CreateAttached("Enter", typeof(bool), typeof(Motion), false, propertyChanged: OnEnterChanged);

	/// <summary>
	/// An element that becomes visible later (a notice, a risk line, an expanded section) rises in instead of
	/// appearing. The first moments after loading and after a list cell was given new data are exempt.
	/// </summary>
	public static readonly BindableProperty OnShowProperty =
		BindableProperty.CreateAttached("OnShow", typeof(bool), typeof(Motion), false, propertyChanged: OnOnShowChanged);

	/// <summary>A label whose text changes while it is on screen (a delay, a time) ticks over: dips and rises in.</summary>
	public static readonly BindableProperty PulseProperty =
		BindableProperty.CreateAttached("Pulse", typeof(bool), typeof(Motion), false, propertyChanged: OnPulseChanged);

	/// <summary>A slow fade in and out, for things that are live ("in progress").</summary>
	public static readonly BindableProperty BreatheProperty =
		BindableProperty.CreateAttached("Breathe", typeof(bool), typeof(Motion), false, propertyChanged: OnBreatheChanged);

	/// <summary>Rotation that is animated to instead of jumped to (an expand chevron). Bind it instead of Rotation.</summary>
	public static readonly BindableProperty TurnProperty =
		BindableProperty.CreateAttached("Turn", typeof(double), typeof(Motion), 0.0, propertyChanged: OnTurnChanged);

	public static bool GetFeedback(BindableObject b) => (bool)b.GetValue(FeedbackProperty);

	public static void SetFeedback(BindableObject b, bool v) => b.SetValue(FeedbackProperty, v);

	public static bool GetEnter(BindableObject b) => (bool)b.GetValue(EnterProperty);

	public static void SetEnter(BindableObject b, bool v) => b.SetValue(EnterProperty, v);

	public static bool GetOnShow(BindableObject b) => (bool)b.GetValue(OnShowProperty);

	public static void SetOnShow(BindableObject b, bool v) => b.SetValue(OnShowProperty, v);

	public static bool GetPulse(BindableObject b) => (bool)b.GetValue(PulseProperty);

	public static void SetPulse(BindableObject b, bool v) => b.SetValue(PulseProperty, v);

	public static bool GetBreathe(BindableObject b) => (bool)b.GetValue(BreatheProperty);

	public static void SetBreathe(BindableObject b, bool v) => b.SetValue(BreatheProperty, v);

	public static double GetTurn(BindableObject b) => (double)b.GetValue(TurnProperty);

	public static void SetTurn(BindableObject b, double v) => b.SetValue(TurnProperty, v);

	private static void OnFeedbackChanged(BindableObject bindable, object oldValue, object newValue)
	{
		if (bindable is not View view || newValue is not true || oldValue is true) return;

		var tap = new TapGestureRecognizer();

		tap.Tapped += (_, _) => _ = TapAsync(view);
		view.GestureRecognizers.Add(tap);

		// Hover never scales (a larger element pushes its text past the clipping edge): the mouse also shines a soft light on what can be pressed (desktop only).
		PointerLight.SetEnabled(view, true);
	}

	private static void OnEnterChanged(BindableObject bindable, object oldValue, object newValue)
	{
		if (bindable is not VisualElement view) return;

		view.Loaded -= EnterLoaded;

		if (newValue is true)
		{
			view.Loaded += EnterLoaded;
		}
	}

	private static void EnterLoaded(object? sender, EventArgs e)
	{
		if (!Enabled || sender is not VisualElement view || !Seen.TryAdd(view, Marker) || IsQuiet || InScrollingList(view))
		{
			return;
		}

		// Siblings come one after another; the base delay lets the page's own transition get going first.
		_ = PlayAsync(view, 20 + (Math.Min(VisibleIndex(view), CascadeCap + 1) * 30), 280);
	}

	private static void OnOnShowChanged(BindableObject bindable, object oldValue, object newValue)
	{
		if (bindable is not VisualElement view || newValue is not true || oldValue is true) return;

		Quiet quiet = QuietOf(view);

		view.PropertyChanged += (_, e) =>
		{
			if (e.PropertyName != VisualElement.IsVisibleProperty.PropertyName
				|| !view.IsVisible
				|| !Enabled
				|| !view.IsLoaded
				|| Environment.TickCount64 < quiet.Until)
			{
				return;
			}

			_ = PlayAsync(view, 0, 320);
		};
	}

	private static void OnPulseChanged(BindableObject bindable, object oldValue, object newValue)
	{
		if (bindable is not Label label || newValue is not true || oldValue is true) return;

		Quiet quiet = QuietOf(label);

		quiet.Text = label.Text;

		label.PropertyChanged += (_, e) =>
		{
			if (e.PropertyName != Label.TextProperty.PropertyName) return;

			string? previous = quiet.Text;

			quiet.Text = label.Text;

			if (!Enabled
				|| !label.IsLoaded
				|| string.IsNullOrEmpty(previous)
				|| previous == label.Text
				|| Environment.TickCount64 < quiet.Until)
			{
				return;
			}

			_ = TickAsync(label);
		};
	}

	private static void OnBreatheChanged(BindableObject bindable, object oldValue, object newValue)
	{
		if (bindable is not VisualElement view) return;

		view.Loaded -= BreatheLoaded;

		if (newValue is true)
		{
			view.Loaded += BreatheLoaded;
		}
	}

	private static void BreatheLoaded(object? sender, EventArgs e)
	{
		if (sender is VisualElement view && Breathing.TryAdd(view, Marker))
		{
			_ = BreatheAsync(view);
		}
	}

	private static void OnTurnChanged(BindableObject bindable, object oldValue, object newValue)
	{
		if (bindable is not VisualElement view) return;

		double to = (double)newValue;

		if (!Enabled || !view.IsLoaded || view.Handler is null)
		{
			view.Rotation = to;
			return;
		}

		_ = TurnAsync(view, to);
	}

	/// <summary>When an element last got data or loaded, so that initial bindings are not animated as changes.</summary>
	private sealed class Quiet
	{
		public long Until;

		public string? Text;
	}

	private static Quiet QuietOf(VisualElement view)
	{
		if (Quiets.TryGetValue(view, out Quiet? existing)) return existing;

		var quiet = new Quiet { Until = Environment.TickCount64 + 800 };

		Quiets.Add(view, quiet);

		view.BindingContextChanged += (_, _) => quiet.Until = Environment.TickCount64 + 400;
		view.Loaded += (_, _) => quiet.Until = Environment.TickCount64 + 700;

		return quiet;
	}

	/// <summary>
	/// Whether the view is an item of a list that is being scrolled: cards that scroll into view appear in place. A rise
	/// per card while the finger flings the list looks restless and costs three animations per new cell; a list that
	/// fills or grows (new results, earlier/later) still rises.
	/// </summary>
	private static bool InScrollingList(VisualElement view)
	{
		for (Element? parent = view.Parent; parent is not null and not Page; parent = parent.Parent)
		{
			if (parent is ItemsView list)
			{
				Quiet scrolled =
					Lists.GetValue(
						list,
						static target =>
						{
							var stamp = new Quiet { Until = 0 };
							target.Scrolled += (_, _) => stamp.Until = Environment.TickCount64 + 400;
							return stamp;
						});

				return Environment.TickCount64 < scrolled.Until;
			}
		}

		return false;
	}

	/// <summary>Position among the visible siblings of the same layout (0 for anything not in a layout).</summary>
	private static int VisibleIndex(VisualElement view)
	{
		if (view.Parent is not Layout layout) return 0;

		int index = 0;

		foreach (IView sibling in layout.Children)
		{
			if (ReferenceEquals(sibling, view)) return index;

			if (sibling is VisualElement { IsVisible: true })
			{
				index++;
			}
		}

		return 0;
	}

	// ---------------------------------------------------------------- building blocks

	/// <summary>
	/// Fades a view in. Owner's rule: nothing moves vertically and nothing scales (a scale moves the top edge too), so
	/// every entrance, reveal, cascade and pop is this fade. Always leaves the view visible, whatever happens, and never
	/// runs twice on the same view.
	/// </summary>
	private static async Task PlayAsync(VisualElement view, int delayMs, uint duration)
	{
		if (!Enabled || !Playing.TryAdd(view, Marker)) return;

		double rest = view.Opacity > 0 ? view.Opacity : 1;

		try
		{
			view.Opacity = 0;

			if (delayMs > 0)
			{
				await Task.Delay(delayMs);
			}

			if (view.Handler is null)
			{
				return; // left the screen meanwhile; the finally block restores it
			}

			await view.FadeToAsync(rest, duration, Easing.CubicOut);
		}
		catch (Exception ex) { DiagnosticLog.Write($"Entrance skipped: {ex.Message}"); }
		finally
		{
			view.Opacity = rest;
			Playing.Remove(view);
		}
	}

	/// <summary>Until then, elements that appear do not play their entrance (a larger motion, the panes, is running).</summary>
	private static long _quietUntil;

	private static bool IsQuiet => Environment.TickCount64 < _quietUntil;

	/// <summary>Entrances of elements that appear in the next <paramref name="milliseconds"/> are skipped (they appear in place).</summary>
	public static void QuietEntrances(uint milliseconds) =>
		_quietUntil = Math.Max(_quietUntil, Environment.TickCount64 + milliseconds);

	/// <summary>Fades a view into place (skipped while entrances are quiet). Always leaves it fully visible.</summary>
	public static Task RevealAsync(VisualElement view, int delayMs = 0, uint duration = 300) =>
		IsQuiet ? Task.CompletedTask : PlayAsync(view, delayMs, duration);

	/// <summary>
	/// Reveals a page's sections one after another (a short wave instead of one big pop). They are the page's entrance:
	/// they play even while row and card entrances are quiet.
	/// </summary>
	private static void Cascade(IView[] views, int stepMs, uint duration)
	{
		if (!Enabled) return;

		try
		{
			int index = 0;

			foreach (IView view in views)
			{
				if (view is VisualElement element && element.IsVisible)
				{
					_ = PlayAsync(element, Math.Min(index, CascadeCap) * stepMs, duration);
					index++;
				}
			}
		}
		catch (Exception ex) { DiagnosticLog.Write($"Cascade skipped: {ex.Message}"); }
	}

	/// <summary>A value that changed: the old one dips out, the new one rises in.</summary>
	private static async Task TickAsync(VisualElement view)
	{
		if (!Enabled || !Playing.TryAdd(view, Marker)) return;

		double rest = view.Opacity > 0 ? view.Opacity : 1;

		try
		{
			// Dips and comes back in place: a changed time never jumps up or down.
			await view.FadeToAsync(rest * 0.2, 70, Easing.CubicIn);
			await view.FadeToAsync(rest, 260, Easing.CubicOut);
		}
		catch (Exception ex) { DiagnosticLog.Write($"Tick skipped: {ex.Message}"); }
		finally
		{
			view.Opacity = rest;
			Playing.Remove(view);
		}
	}

	private static async Task BreatheAsync(VisualElement view)
	{
		try
		{
			while (view.Handler is not null)
			{
				if (!Enabled || !IsShowing(view))
				{
					await WaitUntilWorthAnimatingAsync(view);
					continue;
				}

				long started = Environment.TickCount64;

				await view.FadeToAsync(0.45, 1000, Curves.Emphasized);
				await view.FadeToAsync(1, 1000, Curves.Emphasized);

				// With system animations off (accessibility, battery saver) MAUI finishes them at once: do not spin.
				if (Environment.TickCount64 - started < 1500)
				{
					await Task.Delay(2000);
				}
			}
		}
		catch (Exception ex) { DiagnosticLog.Write($"Breathe stopped: {ex.Message}"); }
		finally
		{
			view.Opacity = 1;
			Breathing.Remove(view);
		}
	}

	private static async Task TurnAsync(VisualElement view, double to)
	{
		try
		{
			await view.RotateToAsync(to, 300, Curves.Emphasized);
		}
		catch (Exception ex) { DiagnosticLog.Write($"Turn skipped: {ex.Message}"); }
		finally
		{
			view.Rotation = to;
		}
	}

	/// <summary>One full turn (a refresh icon after it was pressed).</summary>
	public static async Task SpinAsync(VisualElement view)
	{
		if (!Enabled) return;

		try
		{
			view.Rotation = 0;

			await view.RotateToAsync(360, 640, Curves.Emphasized);
		}
		catch (Exception ex) { DiagnosticLog.Write($"Spin skipped: {ex.Message}"); }
		finally
		{
			view.Rotation = 0;
		}
	}

	/// <summary>Fades a view in: for something that just appeared and deserves a glance.</summary>
	public static Task PopAsync(VisualElement view) => PlayAsync(view, 0, 380);

	/// <summary>Quick press feedback (press in, springy release). Fire and forget.</summary>
	public static async Task TapAsync(VisualElement view)
	{
		if (!Enabled) return;

		// A state-layer dip (Material/Fluent pressed state), never a scale: a shrinking card moves its title.
		if (!Playing.TryAdd(view, Marker)) return;

		double rest = view.Opacity > 0 ? view.Opacity : 1;

		try
		{
			await view.FadeToAsync(rest * 0.6, 70, Easing.CubicOut);
			await view.FadeToAsync(rest, 220, Easing.CubicOut);
		}
		catch (Exception ex) { DiagnosticLog.Write($"Tap feedback skipped: {ex.Message}"); }
		finally
		{
			view.Opacity = rest;
			Playing.Remove(view);
		}
	}

	// ---------------------------------------------------------------- pages

	/// <summary>True between a navigation starting and the target page appearing.</summary>
	private static bool _navigating;

	/// <summary>False for a navigation without a direction (a tab switch): the page only fades.</summary>
	private static bool _sideways = true;

	private static bool _anyPageShown;

	/// <summary>Where the current navigation goes: forward (push) or back (pop).</summary>
	private static bool _back;

	/// <summary>
	/// Hides the page content before its first frame, so the entrance starts from nothing
	/// instead of flashing the finished page first. Call from the page constructor, after
	/// InitializeComponent. A failsafe timer shows the page even if it never appears.
	/// </summary>
	public static void Prepare(ContentPage page)
	{
		// Built this moment, on the theme and density of this moment: nothing to bring up to date when it appears.
		Theme.Born(page);
		Density.Born(page);

		if (!Enabled || Body(page) is not { } content) return;

		content.Opacity = 0;

		page.Dispatcher.DispatchDelayed(TimeSpan.FromMilliseconds(1500), () => content.Opacity = 1);
	}

	/// <summary>Called by the shell when a navigation starts, so entrance and exit move in the right direction.</summary>
	public static void NavigationStarting(bool back, bool sideways = true)
	{
		_back = back;
		_navigating = true;
		_sideways = sideways;
		DiagnosticLog.Write($"[Motion] navigation starts ({(!sideways ? "tab" : back ? "back" : "forward")})");

		// The page that comes moves in as ONE piece. Its cards do not each rise on top of that: a dozen
		// fades and moves running beside the page's own, in the very moment the page is built, laid out and
		// filled, is what made every navigation stutter. Cards still rise when they appear later (a list
		// that arrives, a section that opens).
		QuietEntrances(400);
	}

	/// <summary>
	/// Page exit: the content fades out on the accelerate curve. Runs alongside the shell's own switch;
	/// <see cref="Restore"/> undoes it if the navigation does not happen.
	/// </summary>
	public static async Task ExitPageAsync(ContentPage page, bool back)
	{
		if (!Enabled || Body(page) is not { } content || page.Handler is null)
		{
			DiagnosticLog.Write($"[Motion] exit {page.GetType().Name}: none ({(Enabled ? "no content or handler" : "animations off")})");
			return;
		}

		DiagnosticLog.Write($"[Motion] exit {page.GetType().Name} {(back ? "back" : "forward")}: fade 120 ms");

		try
		{
			// A fade, nothing that moves: a page (and the header at its top) that slides or changes size while
			// it leaves reads as a jolt, and scaling a whole page redraws all of it on every frame.
			await content.FadeToAsync(0, 120, Curves.Accelerate);
		}
		catch (Exception ex) { DiagnosticLog.Write($"[Motion] exit skipped: {ex.Message}"); }
	}

	/// <summary>Shows a page's content again (a navigation that was cancelled or never reached the page).</summary>
	public static void Restore(Page page)
	{
		if (page is ContentPage contentPage && Body(contentPage) is { } content)
		{
			content.Opacity = 1;
			content.TranslationX = 0;
		}
	}

	/// <summary>
	/// Page entrance: the content fades in, gliding 28 dp from the right when pushed and from the left when returned to
	/// (the first page and a tab switch only fade). The sections of the page fade in one after another the first time.
	/// An appearance without a navigation (the app coming back from the background)
	/// shows the page immediately. Call from OnAppearing.
	/// </summary>
	public static void EnterPage(ContentPage page)
	{
		Theme.Revalidate(page);
		Density.Revalidate(page);
		UiDiagnostics.Page(page, "appeared");

		// A page lent to a pane has no entrance of its own (its content sits in the host's frame and moves with the
		// panes), and it must not use up the navigation its host is about to enter with.
		if (page is PanePage { IsLent: true } || Body(page) is not { } content) return;

		bool first = !Entered.TryGetValue(page, out _);
		bool navigated = _navigating;
		_navigating = false;

		if (first)
		{
			Entered.Add(page, new object());
		}

		if (!Enabled || !(first || navigated))
		{
			DiagnosticLog.Write($"[Motion] enter {page.GetType().Name}: at once ({(!Enabled ? "animations off" : "no navigation")})");
			Restore(page);
			return;
		}

		bool initial = !_anyPageShown;
		_anyPageShown = true;

		// A page entrance only FADES: nothing of a page moves, so no header (the native title bar, a pinned search
		// header, a stop row) ever shifts while pages change (the system's own sliding transition is off,
		// Platforms/Android/Resources/anim). A page shown for the first time lets its sections fade in one after
		// another (a short wave, capped); a page returned to comes back as one piece.
		IView[] sections = first ? SectionsOf(content) : [];

		// Horizontal only (Material shared axis X): a pushed page's content glides in from the right, a page returned
		// to from the left; the first page of the app only fades. Nothing ever moves vertically.
		double glide = initial || !navigated || !_sideways ? 0 : _back ? -PageGlide : PageGlide;

		DiagnosticLog.Write($"[Motion] enter {page.GetType().Name}: fade 280 ms, glide {glide:F0}, sections {sections.Length}, {(first ? "first" : "again")}");

		if (sections.Length > 1)
		{
			// The sections' wave starts together with the page's own fade, once the page is really on screen.
			_ = SlideInAsync(content, glide, 280u, () => Cascade(sections, initial ? 50 : 40, initial ? 360u : 300u));
		}
		else
		{
			_ = SlideInAsync(content, glide, 280u);
		}
	}

	/// <summary>Completes once the view is attached to the window and the UI thread has caught up with building it.</summary>
	private static async Task<string> WhenLoadedAsync(VisualElement view)
	{
		string how = "loaded already";

		if (!view.IsLoaded)
		{
			var loaded = new TaskCompletionSource();
			void OnLoaded(object? sender, EventArgs e) => loaded.TrySetResult();

			view.Loaded += OnLoaded;

			try
			{
				long start = Environment.TickCount64;
				how = await Task.WhenAny(loaded.Task, Task.Delay(500)) == loaded.Task
					? $"loaded after {Environment.TickCount64 - start} ms"
					: "not loaded after 500 ms (started anyway)";
			}
			finally
			{
				view.Loaded -= OnLoaded;
			}
		}

		// Then until the UI thread answers on time twice in a row. A heavy page (the journey timeline) is measured,
		// laid out and drawn for the first time right after it is attached; animations run on the clock, so a fade
		// started before that work was over by the time the first frame showed - the page just popped in.
		long settleStart = Environment.TickCount64;
		long last = settleStart;
		int onTime = 0;

		while (onTime < 2 && last - settleStart < 700)
		{
			await Task.Delay(16);

			long now = Environment.TickCount64;
			onTime = now - last < 50 ? onTime + 1 : 0;
			last = now;
		}

		return $"{how}, settled after {last - settleStart} ms";
	}

	/// <summary>How far (dp) a page's content glides in sideways on a navigation.</summary>
	private const double PageGlide = 28;

	private static async Task SlideInAsync(VisualElement content, double fromX, uint duration, Action? alongside = null)
	{
		try
		{
			content.Opacity = 0;
			content.TranslationX = fromX;

			// A page that is heavy to build (the journey timeline) is laid out and drawn for the first time AFTER
			// OnAppearing: a fade started at once was over before its first frame, so that page simply popped in.
			// The entrance waits until the content is in the window, plus one frame for the first layout.
			string how = await WhenLoadedAsync(content);

			if (content.Handler is null)
			{
				DiagnosticLog.Write($"[Motion] entrance dropped: the page left before it was on screen ({how})");
				return;
			}

			DiagnosticLog.Write($"[Motion] entrance starts: {how}");

			alongside?.Invoke();

			// No scale (see ExitPageAsync) and no vertical motion; a sideways glide where the navigation has a direction.
			if (fromX == 0)
			{
				await content.FadeToAsync(1, duration, Easing.CubicOut);
			}
			else
			{
				await Task.WhenAll(content.FadeToAsync(1, duration, Easing.CubicOut),
					content.TranslateToAsync(0, 0, duration, Curves.Decelerate));
			}
		}
		catch (Exception ex) { DiagnosticLog.Write($"[Motion] entrance skipped: {ex.Message}"); }
		finally
		{
			content.Opacity = 1;
			content.TranslationX = 0;
		}
	}

	/// <summary>
	/// What a page's motion moves: the content under the app's page header (<see cref="Controls.PageHeader"/>), which
	/// itself stays put while pages change - only its words change, like a native title bar.
	/// </summary>
	internal static VisualElement? Body(ContentPage page) =>
		page.Content is Grid { Count: 2 } root && root[0] is Controls.PageHeader ? root[1] as VisualElement
			: page.Content;

	/// <summary>The top-level sections of a scrolling page (the children of its single layout), if it has that shape.</summary>
	private static IView[] SectionsOf(VisualElement content)
	{
		Layout? layout =
			content switch
			{
				ScrollView { Content: Layout inner } => inner,
				Layout direct => direct,
				_ => null
			};

		return layout is null ? [] : [.. layout.Children];
	}
}
