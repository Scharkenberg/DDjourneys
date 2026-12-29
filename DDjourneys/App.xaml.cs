using DDjourneys.Core.Api;
using DDjourneys.Core.Diagnostics;
using DDjourneys.Support;

namespace DDjourneys;

public partial class App : Application
{
	private readonly AppSettings _settings;
	private bool _uiStarted;

	/// <summary>
	/// Only what every start needs: the process can be created for a widget update or a notification action and never
	/// show a window, so the user interface (the XAML resources, theme, density, the startup guard) is brought up when the
	/// first window is created (<see cref="StartUi"/>), not here.
	/// </summary>
	public App(AppSettings settings)
	{
		_settings = settings;

		TaskScheduler.UnobservedTaskException += (_, e) =>
		{
			DiagnosticLog.Write($"Unobserved task exception: {e.Exception}");
			e.SetObserved();
		};
	}

	/// <summary>
	/// The user interface of the app, once, just before the first window: remembers whether the last start finished (a crash
	/// while starting leads to a safe start; a process that only served a widget never counted), loads the resources and
	/// applies theme and density.
	/// </summary>
	private void StartUi()
	{
		if (_uiStarted) return;

		_uiStarted = true;

		StartupGuard.Begin();

		if (StartupGuard.FailedStarts > 0)
		{
			DiagnosticLog.Write($"[Start] the previous {StartupGuard.FailedStarts} start(s) did not finish (a crash while starting, or the system ended the app){(StartupGuard.IsSafeStart ? ": safe start" : string.Empty)}");
		}

		InitializeComponent();
		SystemAccessibility.Refresh();

		// Read this moment: the window's first activation has nothing to look up again.
		_lastSystemRefresh = DateTimeOffset.UtcNow;
		SystemAccessibility.Changed += (_, _) => Dense.Refresh();
		Motion.Bind(_settings);
		Theme.Initialize(this, _settings);

		// The app's own text size comes with the theme: rows and touch targets follow it.
		Theme.Changed += (_, _) => Dense.Refresh();
		Density.Initialize(this, _settings);

		Perf.Start("resources");

		// Still alive after building the first page: this start counts as finished. By the clock, not by the shell's first
		// Navigated: on the desktop that does not come while only the planner is shown.
		Dispatcher.DispatchDelayed(TimeSpan.FromSeconds(5), () =>
		{
			StartupGuard.Complete();
			Perf.EndStart();
		});
	}

	private static DateTimeOffset _lastSystemRefresh;

	/// <summary>The accent colour and the accessibility options (text size, animations) can change in the background.</summary>
	private static void RefreshSystemSettings()
	{
		DateTimeOffset now = DateTimeOffset.UtcNow;

		// Resume raises Resumed and Activated together: one pass is enough (the next activation runs it again).
		if (now - _lastSystemRefresh < TimeSpan.FromSeconds(1)) return;

		_lastSystemRefresh = now;

		Theme.Refresh();
		SystemAccessibility.Refresh();
	}

	private static bool _upkeepScheduled;

	/// <summary>
	/// The DVB plans are part of the offline set: once a week, a while after the start, on the connection the offline switch
	/// allows. An app put away by then leaves it to its next window.
	/// </summary>
	private void ScheduleNetworkMapUpkeep()
	{
		if (_upkeepScheduled || StartupGuard.IsSafeStart) return;

		_upkeepScheduled = true;

		_ = Task.Run(
			async () =>
			{
				try
				{
					await Task.Delay(TimeSpan.FromSeconds(45)).ConfigureAwait(false);

					if (!AppVisibility.IsShown)
					{
						_upkeepScheduled = false;

						return;
					}

					CityTilesStore.RemoveOldTiles();

					if (IPlatformApplication.Current?.Services.GetService<NetworkMapStore>() is { } store)
					{
						await store.SyncAsync(_settings.CityTilesWifiOnly).ConfigureAwait(false);
					}
				}
				catch (Exception ex) { DiagnosticLog.Write($"[Network map] upkeep failed: {ex.Message}"); }
			});
	}

	private static bool _warmedUp;

	/// <summary>
	/// The first search, board or place lookup of a start would pay for the connection to the timetable service
	/// (name lookup, TCP, TLS: several round trips on a phone network); it is opened in the background while the
	/// first page builds. Only with a network (an offline start throws nothing) and not in a safe start.
	/// </summary>
	private static void WarmUpConnections()
	{
		if (_warmedUp || StartupGuard.IsSafeStart) return;

		_warmedUp = true;

		// All of it off the UI thread: asking for the network and building the client took 28 ms of a start on Windows.
		_ = Task.Run(async () =>
		{
			if (Connectivity.Current.NetworkAccess == NetworkAccess.Internet
				&& IPlatformApplication.Current?.Services.GetService<ApiClient>() is { } api)
			{
				await api.WarmUpAsync(InterfaceSchemas.VvoWebApiUrl).ConfigureAwait(false);
			}
		});
	}

	protected override Window CreateWindow(IActivationState? activationState)
	{
		StartUi();
		WarmUpConnections();
		ScheduleNetworkMapUpkeep();

		var window = new Window(new AppShell(_settings));

		window.Resumed += (_, _) => RefreshSystemSettings();
		window.Activated += (_, _) => RefreshSystemSettings();

		// Closed or put away within the first seconds: that is no crash.
		window.Stopped += (_, _) => StartupGuard.Complete();
		window.Destroying += (_, _) => StartupGuard.Complete();

#if WINDOWS
		Platforms.Windows.WindowPlacement.Prepare(window);
#endif
		Perf.Start("window");

		return window;
	}
}
