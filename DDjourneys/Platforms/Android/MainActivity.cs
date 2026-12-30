using Android.App;
using Android.Content;
using Android.Content.PM;
using DDjourneys.Contract;
using DDjourneys.Core.Contract;
using DDjourneys.Core.Diagnostics;
using DDjourneys.Core.Tracking.Live;
using DDjourneys.Support;
using DDjourneys.Tracking;

namespace DDjourneys.Platforms.Android;

// External contract: ddjourneys:// links and the CONTRACT action (docs/EXTERNAL_CONTRACT.md).
[IntentFilter(
	[Intent.ActionView],
	Categories = [Intent.CategoryDefault, Intent.CategoryBrowsable],
	DataScheme = ContractVersion.Scheme)]
[IntentFilter(
	[ContractVersion.AndroidAction],
	Categories = [Intent.CategoryDefault])]
// Map links (geo:): "take me there" from any app that shows a place. There is no filter for plain text
// shares: Android matches a share target by MIME type only, never by what the text says, so a text/plain
// filter would put the app into every share sheet on the device.
[IntentFilter(
	[Intent.ActionView],
	Categories = [Intent.CategoryDefault, Intent.CategoryBrowsable],
	DataScheme = "geo")]
// A keyboard, a mouse, a dock or another display must not build the app anew: the journey on screen would be gone.
[Activity(Theme = "@style/DD.SplashTheme", MainLauncher = true, Exported = true, LaunchMode = LaunchMode.SingleTop, ConfigurationChanges = ConfigChanges.ScreenSize | ConfigChanges.Orientation | ConfigChanges.UiMode | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize | ConfigChanges.Density
	| ConfigChanges.Keyboard | ConfigChanges.KeyboardHidden | ConfigChanges.Navigation | ConfigChanges.Touchscreen | ConfigChanges.ColorMode)]
// Desktop windowing and split screen: the first size of a window and how small it may become.
[LayoutAttribute(DefaultWidth = "500dp", DefaultHeight = "800dp", MinWidth = "320dp", MinHeight = "320dp")]
public class MainActivity : MauiAppCompatActivity
{
	protected override void OnCreate(global::Android.OS.Bundle? savedInstanceState)
	{
		base.OnCreate(savedInstanceState);

		// Back on another tab's bare root switches to the planner instead of ending the app; registered
		// after MAUI's callback (so asked before it) and before the pane callback (so asked after that).
		TabBackCallback.Register(this);

		// After MAUI's own callback, so it is asked first: back closes the deepest pane while there is one.
		PaneBackCallback.Register(this);

		SystemBars.Apply(this, Support.Theme.IsDark);

		// The keyboard lies over the window and moves nothing of it: resizing (App.xaml) lifted the tab bar onto the keyboard,
		// with the end of every list behind it. Android 11 and later still report the keyboard's insets in this mode, and the
		// page frame pads its body by what the keyboard covers (FramedPage). Older versions report none: they keep the resize.
		if (OperatingSystem.IsAndroidVersionAtLeast(30))
		{
			Window?.SetSoftInputMode(global::Android.Views.SoftInput.AdjustNothing);
		}

		// A cold start from a notification: the request waits until the shell is ready.
		// Not when the activity is recreated (rotation, theme): that intent was handled already.
		if (savedInstanceState is null)
		{
			Accept(Intent);
			WarmUpWebView();
		}
	}

	/// <summary>
	/// The first web view of a process costs a few hundred ms (provider load, renderer start). A throwaway one is created once
	/// the app is idle, so the map page finds the engine warm. Only for the Leaflet engine: the vector map is native.
	/// </summary>
	private static void WarmUpWebView()
	{
		if (StartupGuard.IsSafeStart || MapAvailability.Engine != MapEngine.Leaflet) return;

		var handler = new global::Android.OS.Handler(global::Android.OS.Looper.MainLooper!);

		handler.PostDelayed(() =>
		{
			if (!AppVisibility.IsShown) return;

			try
			{
				var probe = new global::Android.Webkit.WebView(global::Android.App.Application.Context);
				handler.PostDelayed(probe.Destroy, 3000);
			}
			catch (Exception ex) { DiagnosticLog.Write($"[Start] web view warm-up skipped: {ex.Message}"); }
		}, 4000);
	}

	public override void OnConfigurationChanged(global::Android.Content.Res.Configuration newConfig)
	{
		base.OnConfigurationChanged(newConfig);
		ExpectWidth(newConfig);

		// The system switched light/dark (the activity is not recreated): follow it, bars included.
		Support.Theme.Refresh();
		SystemBars.Apply(this, Support.Theme.IsDark, again: true);
		PaletteShellHandler.WindowChanged();
	}

	/// <summary>Turned: the layout has not run yet. The notch, at the top before, takes its height from the width now.</summary>
	private void ExpectWidth(global::Android.Content.Res.Configuration config)
	{
		if (Shell.Current?.CurrentPage is not Support.PanePage page) return;

		int notch = 0;

		if (OperatingSystem.IsAndroidVersionAtLeast(28) && Window?.DecorView.RootWindowInsets?.DisplayCutout is { } cutout)
		{
			notch = Math.Max(Math.Max(cutout.SafeInsetTop, cutout.SafeInsetBottom), Math.Max(cutout.SafeInsetLeft, cutout.SafeInsetRight));
		}

		bool sideways = config.ScreenWidthDp > config.ScreenHeightDp;

		page.Expect(config.ScreenWidthDp - (sideways ? notch / (Resources?.DisplayMetrics?.Density ?? 1) : 0));
	}

	protected override void OnNewIntent(Intent? intent)
	{
		base.OnNewIntent(intent);

		Intent = intent;

		Accept(intent);

		ContractEntry.Deliver();
	}

	private FoldWatcher? _folds;

	// The app's window is on screen between start and stop: looping animations and the periodic work of pages
	// ask AppVisibility, so nothing of it runs behind another app or with the screen off.
	protected override void OnStart()
	{
		base.OnStart();
		AppVisibility.Set(true);

		if (FoldWatcher.CanFold) (_folds ??= new FoldWatcher(this)).Start(this);
	}

	protected override void OnStop()
	{
		_folds?.Stop();
		AppVisibility.Set(false);
		base.OnStop();
	}

	protected override void OnResume()
	{
		base.OnResume();

		SystemBars.Apply(this, Support.Theme.IsDark);

		NativeStyling.Refresh();

		if (!StartupGuard.IsSafeStart)
		{
			AndroidShortcuts.Publish(this);
		}

		// Off the UI thread and after the first frame: the tracking graph is built here on a cold start.
		_ = Task.Run(TrackingEntry.ResumeAsync);

		if (Service<TrackedJourneyNavigator>() is { } navigator)
		{
			_ = navigator.DeliverAsync();
		}

		ContractEntry.Deliver();
	}

	/// <summary>
	/// A tapped live notification opens its followed journey; a contract link or intent from another
	/// app is queued for the inbox. An intent replayed from the recents list is old news: Android
	/// re-delivers the launching intent then, and it must not repeat.
	/// </summary>
	private static void Accept(Intent? intent)
	{
		if (intent is null || (intent.Flags & ActivityFlags.LaunchedFromHistory) != 0) return;

		// Long press on the app icon: "take me home", "departures from here".
		if (intent.Action == AppShortcuts.AndroidAction)
		{
			AppShortcuts.Submit(AppShortcuts.Parse(intent.GetStringExtra(AppShortcuts.ExtraKey)));

			// Consumed: a recreated activity must not run it again.
			intent.SetAction(Intent.ActionMain);

			return;
		}

		if (intent.Action == TrackingActions.Open)
		{
			Service<TrackedJourneyNavigator>()?.Request(intent.GetStringExtra(TrackingActions.PlanIdKey));

			return;
		}

		// The recovery search of a missed connection: the planner opens through the tracker, like the
		// notification buttons of the live surface.
		if (intent.Action == TrackingActions.Replan
			&& intent.GetStringExtra(TrackingActions.PlanIdKey) is { Length: > 0 } replanId)
		{
			_ = Task.Run(() => TrackingEntry.Bridge().HandleActionAsync(TrackingActions.Replan, replanId));

			// Consumed: a recreated activity must not run it again.
			intent.SetAction(Intent.ActionMain);

			return;
		}

		if (ContractIntentReader.Read(intent) is { } request)
		{
			ContractEntry.Submit(request);

			// Consumed: a recreated activity must not run it again.
			intent.SetAction(Intent.ActionMain);
			intent.SetData(null);
		}
	}

	private static T? Service<T>()
		where T : class => IPlatformApplication.Current?.Services.GetService<T>();
}
