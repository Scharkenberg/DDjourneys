using DDjourneys.Core.Diagnostics;
using System.Runtime.CompilerServices;

namespace DDjourneys.Support;

/// <summary>
/// Central switch and helpers for animations. <see cref="Enabled"/> is the one decision; what plays an animation asks it:
/// MAUI's ticker (<see cref="MotionTicker"/>: every FadeTo, RotateTo and Animation jumps to its end while it is off), UIKit
/// (iOS) and the maps and plans (<c>MapTheme.Motion</c>). So an animation needs no check of its own; only what loops for
/// ever, scrolls or prepares a hidden start asks <see cref="Enabled"/>. The pressed state and what a finger moves always show.
/// Rules: never block interaction, never leave a view invisible, never throw.
/// <para>
/// Budget (owner, latency round 2026-12-19): nothing delays content and no animation runs longer than 120 ms. A page
/// appears complete on its first frame (no page entrance or exit, no cascade, no card entrance); the pressed state is
/// native and starts on touch-down (<see cref="PressFeedback"/>). What is left: <c>Motion.OnShow</c> (late content fades
/// in), <c>Motion.Pulse</c> (a changed value dips), <c>Breathe</c>, <c>Turn</c>, <see cref="SpinAsync"/> and the panes.
/// </para>
/// </summary>
public static class Motion
{
	/// <summary>The longest any animation that shows content may take.</summary>
	private const uint Ceiling = 120;

	private static readonly object Marker = new();

	/// <summary>Views that are being animated in right now: a second entrance on the same view is skipped.</summary>
	private static readonly ConditionalWeakTable<VisualElement, object> Playing = [];

	private static readonly ConditionalWeakTable<VisualElement, object> Breathing = [];
	private static readonly ConditionalWeakTable<VisualElement, Quiet> Quiets = [];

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
#if IOS
			// What iOS animates by itself: the blend between tabs, sheets, switches.
			UIKit.UIView.AnimationsEnabled = value;
#endif
			Changed?.Invoke(null, EventArgs.Empty);
		}
	} = true;

	/// <summary><see cref="Enabled"/> has changed.</summary>
	public static event EventHandler? Changed;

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
		Motion.Changed += Woke;

		try
		{
			await Task.WhenAny(wake.Task, Task.Delay(TimeSpan.FromSeconds(30)));
		}
		finally
		{
			view.PropertyChanged -= Changed;
			view.Unloaded -= Woke;
			shell?.Navigated -= Woke;
			AppVisibility.Changed -= Woke;
			Motion.Changed -= Woke;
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
	/// Press and hover feedback for anything tappable: <c>support:Motion.Feedback="True"</c>. The pressed state shows on
	/// touch-down (<see cref="PressFeedback"/>); the mouse pointer (desktop) shines a soft light on it. Never replaces the
	/// element's own recognizers.
	/// </summary>
	public static readonly BindableProperty FeedbackProperty =
		BindableProperty.CreateAttached("Feedback", typeof(bool), typeof(Motion), false, propertyChanged: OnFeedbackChanged);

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

		// Hover never scales (a larger element pushes its text past the clipping edge): the mouse shines a soft light on
		// what can be pressed (desktop only), and the press makes it stronger.
		PointerLight.SetEnabled(view, true);
		PressFeedback.Attach(view);
	}

	private static void OnOnShowChanged(BindableObject bindable, object oldValue, object newValue)
	{
		if (bindable is not VisualElement view || newValue is not true || oldValue is true) return;

		Quiet quiet = QuietOf(view);

		view.PropertyChanged += (_, e) =>
		{
			if (e.PropertyName != VisualElement.IsVisibleProperty.PropertyName
				|| !view.IsVisible
				|| !view.IsLoaded
				|| Environment.TickCount64 < quiet.Until)
			{
				return;
			}

			_ = PlayAsync(view);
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

			if (!label.IsLoaded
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

		if (!view.IsLoaded || view.Handler is null)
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

	// ---------------------------------------------------------------- building blocks

	/// <summary>
	/// Fades a view in (<see cref="Ceiling"/>). Owner's rule: nothing moves vertically and nothing scales (a scale moves
	/// the top edge too), so every reveal is this fade. Always leaves the view visible, whatever happens, and never
	/// runs twice on the same view.
	/// </summary>
	private static async Task PlayAsync(VisualElement view)
	{
		if (!Playing.TryAdd(view, Marker)) return;

		double rest = view.Opacity > 0 ? view.Opacity : 1;

		try
		{
			view.Opacity = 0;

			await view.FadeToAsync(rest, Ceiling, Easing.CubicOut);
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
	public static Task RevealAsync(VisualElement view) => IsQuiet ? Task.CompletedTask : PlayAsync(view);

	/// <summary>A value that changed: the old one dips out, the new one rises in.</summary>
	private static async Task TickAsync(VisualElement view)
	{
		if (!Playing.TryAdd(view, Marker)) return;

		double rest = view.Opacity > 0 ? view.Opacity : 1;

		try
		{
			// Dips and comes back in place: a changed time never jumps up or down.
			await view.FadeToAsync(rest * 0.2, 50, Easing.CubicIn);
			await view.FadeToAsync(rest, Ceiling, Easing.CubicOut);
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

	// ---------------------------------------------------------------- pages

	/// <summary>
	/// Call from the page constructor, after InitializeComponent: the page was built on the theme and density of this
	/// moment, so there is nothing to bring up to date when it appears.
	/// </summary>
	public static void Prepare(ContentPage page)
	{
		Theme.Born(page);
		Density.Born(page);
		Perf.Mark($"{page.GetType().Name} built");
	}

	/// <summary>
	/// Called by the shell when a navigation starts: the rows and cards of the page that comes appear in place (no
	/// late-content fades while it is built).
	/// </summary>
	public static void NavigationStarting(ShellNavigationSource how)
	{
		DiagnosticLog.Write($"[Motion] navigation starts ({how})");
#if IOS
		// iOS blends the tabs into each other by itself: a fade of ours on top emptied the page that comes for a moment.
		_navigating = how != ShellNavigationSource.ShellSectionChanged;
#else
		_navigating = true;
#endif
		QuietEntrances(400);
	}

	/// <summary>True between a navigation starting and the target page appearing.</summary>
	private static bool _navigating;

	/// <summary>The page entrance (owner: 80 ms): a fade of the body that starts the moment it is loaded, never later.</summary>
	private const uint PageFade = 80;

	/// <summary>
	/// Shows a page's content (also a page that hid it on purpose: the planner while input mode opens the search). Call
	/// from OnAppearing. After a navigation the body fades in over <see cref="PageFade"/> from its first load; nothing
	/// moves and nothing waits for the UI thread to settle.
	/// </summary>
	public static void EnterPage(ContentPage page)
	{
		Theme.Revalidate(page);
		Density.Revalidate(page);
		UiDiagnostics.Page(page, "appeared");

		// A page lent to a pane sits in the host's frame: its content is the pane's.
		if (page is PanePage { IsLent: true } || Body(page) is not { } content) return;

		bool navigated = _navigating;
		_navigating = false;
		content.TranslationX = 0;
		Perf.Follow(page, content);

		if (!Enabled || !navigated)
		{
			content.Opacity = 1;
			return;
		}

		content.Opacity = 0;

		if (content.IsLoaded)
		{
			_ = FadeInAsync(content);
			return;
		}

		void Loaded(object? sender, EventArgs e)
		{
			content.Loaded -= Loaded;
			_ = FadeInAsync(content);
		}

		content.Loaded += Loaded;

		// A body that never loads (the page left at once) must not stay invisible.
		content.Dispatcher.DispatchDelayed(TimeSpan.FromMilliseconds(400), () =>
		{
			content.Loaded -= Loaded;

			if (content.Opacity == 0 && !Playing.TryGetValue(content, out _))
			{
				content.Opacity = 1;
			}
		});
	}

	private static async Task FadeInAsync(VisualElement content)
	{
		if (!Playing.TryAdd(content, Marker)) return;

#if ANDROID
		// A whole page drawn at partial alpha goes through an off-screen buffer every frame unless it has a layer of its own.
		var native = content.Handler?.PlatformView as global::Android.Views.View;
		native?.SetLayerType(global::Android.Views.LayerType.Hardware, null);
#endif
		try
		{
			await content.FadeToAsync(1, PageFade, Easing.CubicOut);
		}
		catch (Exception ex) { DiagnosticLog.Write($"[Motion] page fade skipped: {ex.Message}"); }
		finally
		{
			content.Opacity = 1;
			Playing.Remove(content);
#if ANDROID
			native?.SetLayerType(global::Android.Views.LayerType.None, null);
#endif
		}
	}

	/// <summary>The content under the app's page header (<see cref="Controls.PageHeader"/>), or the page's whole content.</summary>
	internal static VisualElement? Body(ContentPage page) =>
		page is FramedPage { Stage: { } stage } ? stage : page.Content;
}
