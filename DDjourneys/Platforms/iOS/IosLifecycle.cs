using DDjourneys.Contract;
using DDjourneys.Core.Diagnostics;
using DDjourneys.Core.Tracking;
using DDjourneys.Core.Tracking.Live;
using DDjourneys.Localization;
using DDjourneys.Platforms.iOS.LiveJourney;
using DDjourneys.Support;
using DDjourneys.Tracking;
using Foundation;
using Microsoft.Maui.LifecycleEvents;
using Microsoft.Maui.Platform;
using UIKit;

namespace DDjourneys.Platforms.iOS;

/// <summary>What <c>MainActivity</c> does on Android: links, quick actions, visibility and the return to the foreground.</summary>
internal static class IosLifecycle
{
	public static void Configure(ILifecycleBuilder events) =>
		events.AddiOS(
			ios => ios
				.FinishedLaunching((_, _) =>
				{
					// Both must be in place before the launch is over: a tapped notification and a background run start the app.
					NotificationHost.Register();
					WatchedLinesTask.Register();

					return true;
				})
				// A cold start by a link; a cold start by a quick action comes as PerformActionForShortcutItem.
				.SceneWillConnect((scene, _, options) =>
				{
					// A window on the iPad: never narrower than a phone.
					if (scene is UIWindowScene { SizeRestrictions: { } limits }) limits.MinimumSize = new CoreGraphics.CGSize(360, 480);

					Open(options.UrlContexts);
				})
				.SceneOpenUrl((_, contexts) => Open(contexts))
				.PerformActionForShortcutItem((_, item, done) =>
				{
					AppShortcut? shortcut = AppShortcuts.Parse(item.Type);

					AppShortcuts.Submit(shortcut);
					done(shortcut is not null);
				})
				.SceneOnResignActivation(_ => (Service<ITrackingRuntime>() as IosTrackingRuntime)?.OnLeaving())
				.SceneWillEnterForeground(_ => AppVisibility.Set(true))
				.SceneDidEnterBackground(_ =>
				{
					AppVisibility.Set(false);
					WatchedLinesTask.Sync();
				})
				.WindowSceneDidUpdateCoordinateSpace((scene, _, _, _) => LogSize(scene))
				.SceneOnActivated(OnActivated));

	private static CoreGraphics.CGSize _size;

	/// <summary>The screen turned or the window was resized: what the scene says and what the window and the page made of it.</summary>
	private static void LogSize(UIWindowScene scene)
	{
		// iOS also reports it several times for its pictures of an app that goes to the background: only a new size counts.
		CoreGraphics.CGSize size = SpaceOf(scene).Size;

		if (size == _size) return;

		_size = size;
		LogNow("resized");
		Application.Current?.Dispatcher.DispatchDelayed(TimeSpan.FromSeconds(1), () => LogNow("1 s later"));

		void LogNow(string when)
		{
			CoreGraphics.CGRect space = SpaceOf(scene);
			UIWindow? window = scene.Windows is [var first, ..] ? first : null;
			Page? page = Shell.Current?.CurrentPage;

			DiagnosticLog.Write(
				$"[UI] {when}: scene {(double)space.Width:F0}x{(double)space.Height:F0}, "
				+ $"window {(double)(window?.Bounds.Width ?? 0):F0}x{(double)(window?.Bounds.Height ?? 0):F0}, "
				+ $"root {(double)(window?.RootViewController?.View?.Bounds.Width ?? 0):F0}, "
				+ $"{page?.GetType().Name} {page?.Width ?? 0:F0}x{page?.Height ?? 0:F0}");
		}
	}

	private static CoreGraphics.CGRect SpaceOf(UIWindowScene scene) =>
		(OperatingSystem.IsIOSVersionAtLeast(26) ? scene.EffectiveGeometry.CoordinateSpace : scene.CoordinateSpace).Bounds;

	private static bool Open(NSSet<UIOpenUrlContext>? contexts)
	{
		if (contexts is null) return false;

		bool any = false;

		foreach (UIOpenUrlContext context in contexts)
		{
			if (context.Url?.AbsoluteString is not { Length: > 0 } link) continue;

			// A tap on the Live Activity (LiveActivity/JourneyWidget.swift).
			if (context.Url.Host == "followed")
			{
				if (Service<TrackedJourneyNavigator>() is { } navigator)
				{
					navigator.Request(NSUrlComponents.FromUrl(context.Url, false)?.QueryItems?.FirstOrDefault()?.Value);
					_ = navigator.DeliverAsync();
				}

				any = true;
				continue;
			}

			ContractEntry.SubmitUri(link);
			any = true;
		}

		return any;
	}

	private static bool _themed;

	private static void OnActivated(UIScene scene)
	{
		AppVisibility.Set(true);
		Tint();

		if (!_themed)
		{
			_themed = true;
			if (scene is UIWindowScene { Windows: [var window, ..] }) Folds.Watch(window);
			Theme.Changed += (_, _) => Tint();
		}

		if (!StartupGuard.IsSafeStart) PublishShortcuts();

		// At once: when the tracking resumes below (a request later) the app may already have been left again, and one that
		// believes itself in front asks for no location when it leaves.
		(Service<ITrackingRuntime>() as IosTrackingRuntime)?.OnForeground();

		// Off the UI thread and after the first frame: the tracking graph is built here on a cold start.
		_ = Task.Run(ResumeTrackingAsync);

		if (Service<TrackedJourneyNavigator>() is { } navigator) _ = navigator.DeliverAsync();

		ContractEntry.Deliver();
	}

	/// <summary>Caret, selection and the system's own buttons (wheels, alerts) wear the palette's accent.</summary>
	private static void Tint()
	{
		UIColor accent = Theme.ColorOf("Accent", Colors.Teal).ToPlatform();

		foreach (UIScene scene in UIApplication.SharedApplication.ConnectedScenes)
		{
			if (scene is not UIWindowScene { Windows: { } windows }) continue;

			foreach (UIWindow window in windows) window.TintColor = accent;
		}
	}

	private static string _published = string.Empty;

	/// <summary>The quick actions of the app icon, in the language chosen in the app.</summary>
	private static void PublishShortcuts()
	{
		ExtrasStrings strings = LocalizationService.Current.CurrentStrings.Extras;
		string signature = $"{strings.ShortcutHome}|{strings.ShortcutDepartures}";

		if (_published == signature) return;

		_published = signature;

		UIApplication.SharedApplication.ShortcutItems =
		[
			new UIApplicationShortcutItem(AppShortcuts.IdOf(AppShortcut.Home), strings.ShortcutHome, null,
				UIApplicationShortcutIcon.FromSystemImageName("house"), null),
			new UIApplicationShortcutItem(AppShortcuts.IdOf(AppShortcut.DeparturesHere), strings.ShortcutDepartures, null,
				UIApplicationShortcutIcon.FromSystemImageName("tram"), null)
		];
	}

	internal static T? Service<T>()
		where T : class => IPlatformApplication.Current?.Services.GetService<T>();

	/// <summary>Reloads the followed journeys and restarts monitoring (iOS may have suspended the app meanwhile).</summary>
	private static async Task ResumeTrackingAsync()
	{
		try
		{
			// After starts that did not finish the first screen comes first: tracking resumes later.
			await Task.Delay(StartupGuard.IsSafeStart ? TimeSpan.FromSeconds(20) : TimeSpan.FromMilliseconds(400)).ConfigureAwait(false);

			// Resolving the tracker creates it (and attaches it to the bridge) on a cold start.
			_ = Service<IJourneyTracker>();

			if (Service<TrackingCallbackBridge>() is { } bridge) await bridge.ResumeAsync().ConfigureAwait(false);

			(Service<ILiveJourneySurface>() as IosLiveJourneySurface)?.OnForeground();
		}
		catch (Exception ex) { DiagnosticLog.Write($"Journey tracking resume failed: {ex.Message}"); }
	}
}
