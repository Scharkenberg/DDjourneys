using DDjourneys.Pages;
using DDjourneys.Support;

namespace DDjourneys;

public partial class AppShell : Shell
{
	public AppShell(AppSettings settings)
	{
		InitializeComponent();

		// The phone shows the tab bar, every other form factor keeps the single door (the planner). The one not
		// needed leaves the tree here, before anything is shown: Shell builds a tab's page only when the tab is
		// first opened, so the planner exists only once, and with one door gone the "plan" route is unambiguous.
		if (TabRoots.Enabled)
		{
			Items.Remove(SingleDoor);

			// The start screen choice (Settings): which tab the app opens on. Setting the tab bar's current tab is
			// no navigation: the shell opens right on it, nothing flashes.
			if (settings.StartScreen == StartScreen.Map)
			{
				PhoneTabs.CurrentItem = MapTab;
			}
		}
		else
		{
			Items.Remove(PhoneTabs);
		}

		// Up and showing a page for a few seconds: this start counts as finished (see StartupGuard).
		Navigated += OnFirstNavigated;

		// Pushed pages are routes only. Only the home page is a ShellContent.
		Routing.RegisterRoute(Routes.PlaceSearch, typeof(PlaceSearchPage));
		Routing.RegisterRoute(Routes.Results, typeof(ResultsPage));
		Routing.RegisterRoute(Routes.Journey, typeof(JourneyPage));
		Routing.RegisterRoute(Routes.Settings, typeof(SettingsPage));
		Routing.RegisterRoute(Routes.Appearance, typeof(AppearancePage));
		Routing.RegisterRoute(Routes.Tracked, typeof(TrackedJourneysPage));
		Routing.RegisterRoute(Routes.Expert, typeof(ExpertPage));
		Routing.RegisterRoute(Routes.Routing, typeof(RoutingSettingsPage));
		Routing.RegisterRoute(Routes.StartSettings, typeof(StartSettingsPage));
		Routing.RegisterRoute(Routes.Providers, typeof(ProvidersPage));
		Routing.RegisterRoute(Routes.About, typeof(AboutPage));
		Routing.RegisterRoute(Routes.Departures, typeof(DeparturesPage));
		Routing.RegisterRoute(Routes.Run, typeof(RunPage));
		Routing.RegisterRoute(Routes.Disruptions, typeof(DisruptionsPage));
		Routing.RegisterRoute(Routes.Disruption, typeof(DisruptionPage));
		Routing.RegisterRoute(Routes.Vehicles, typeof(VehiclesPage));
		Routing.RegisterRoute(Routes.Map, typeof(MapPage));
		Routing.RegisterRoute(Routes.NetworkMap, typeof(ZonePlanPage));
		Routing.RegisterRoute(Routes.ZonePlan, typeof(ZonePlanPage));
#if WINDOWS
		Routing.RegisterRoute(Routes.WidgetSetup, typeof(WidgetSetupPage));
#endif

		Navigating += OnNavigating;

		// Whether Back closes a pane depends on the page in front (Android's back callback follows it).
		Navigated += (_, _) => Panes.NotifyBackChanged();
	}

	private void OnFirstNavigated(object? sender, ShellNavigatedEventArgs e)
	{
		Navigated -= OnFirstNavigated;

		Dispatcher.DispatchDelayed(TimeSpan.FromSeconds(3), StartupGuard.Complete);
	}

	/// <summary>
	/// A navigation starts: the page that comes is built without late-content fades. Nothing is animated here - the
	/// system's switch is instant and the page left stays as it is until it is covered. Deliberately no navigation
	/// deferral: the shell throws when a second navigation starts while one is deferred, and a double tap must stay harmless.
	/// </summary>
	private void OnNavigating(object? sender, ShellNavigatingEventArgs e)
	{
		// Pages moving between the Shell stack and panes (the window width changed) are no navigation the user made.
		if (Panes.IsRearranging || e.Cancelled) return;

		Perf.Mark($"shell navigating ({e.Source})");
		Motion.NavigationStarting(e.Source.ToString());
	}
}
