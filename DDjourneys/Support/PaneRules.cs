using DDjourneys.Pages;

namespace DDjourneys.Support;

/// <summary>How many panes a width has room for, and how a page is made anew when it moves between the Shell stack and a pane.</summary>
public static class PaneRules
{
	/// <summary>Width (dp) one pane needs at the density in effect: at 360, 720 dp give two panes (a phone in landscape included), 1080 three, and so on.</summary>
	public static double MinPaneWidth => Density.Profile.PaneWidth;

	/// <summary>A pane count is kept until the width is this much below its limit, so a width near a limit does not flip back and forth.</summary>
	public const double Hysteresis = 40;

	/// <summary>Never more panes than this side by side (the flows are never deeper).</summary>
	public const int MaxPanes = 5;

	/// <summary>How many panes fit side by side in <paramref name="width"/>, given the count shown now.</summary>
	public static int Columns(double width, int current)
	{
		int fits = Math.Clamp((int)(width / MinPaneWidth), 1, MaxPanes);

		return current > fits && current <= MaxPanes && width >= (current * MinPaneWidth) - Hysteresis
			? current
			: fits;
	}

	/// <summary>Panes in one area of a folded display (at least one: each side of a fold gets a pane).</summary>
	public static int Region(double width) => Math.Clamp((int)(width / MinPaneWidth), 1, MaxPanes);

	/// <summary>
	/// A new instance of a page on the old one's view model (no reflection: the constructors are named here). A page
	/// without one keeps its state in its query (<see cref="PanePage.RecreationQuery"/>). The tabs' own pages never move.
	/// </summary>
	internal static PanePage? Recreate(PanePage old, IServiceProvider services) =>
		old switch
		{
			PlaceSearchPage { BindingContext: PlaceSearchViewModel vm } => new PlaceSearchPage(vm),
			ResultsPage { BindingContext: ResultsViewModel vm } => new ResultsPage(vm),
			JourneyPage { BindingContext: JourneyViewModel vm } => new JourneyPage(vm),
			DeparturesPage { BindingContext: DeparturesViewModel vm } => new DeparturesPage(vm),
			RunPage { BindingContext: RunViewModel vm } => new RunPage(vm),
			VehiclesPage { BindingContext: VehiclesViewModel vm } => new VehiclesPage(vm),
			TrackedJourneysPage { BindingContext: TrackedJourneysViewModel vm } => new TrackedJourneysPage(vm),
			DisruptionsPage { BindingContext: DisruptionsViewModel vm } => new DisruptionsPage(vm),
			ExpertPage { BindingContext: ExpertViewModel vm } => new ExpertPage(vm),
			AppearancePage { BindingContext: AppearanceViewModel vm } => new AppearancePage(vm),
			StartSettingsPage { BindingContext: StartSettingsViewModel vm } => new StartSettingsPage(vm),
			ProvidersPage { BindingContext: ProvidersViewModel vm } => new ProvidersPage(vm),
			RoutingSettingsPage { BindingContext: RoutingSettingsViewModel vm } => new RoutingSettingsPage(vm),
			_ => services.GetService(old.GetType()) as PanePage
		};
}
