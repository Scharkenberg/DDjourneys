using DDjourneys.Controls;
using DDjourneys.Localization;
using DDjourneys.Pages;
using Location = DDjourneys.Core.Models.Location;

namespace DDjourneys.Support;

/// <summary>What can be done at a stop that a map or a plan shows.</summary>
public enum StopAction
{
	None,
	Departures,
	JourneyTo,
	JourneyFrom,
	Share
}

/// <summary>
/// The one stop sheet of every surface that shows stops (the explore map, the plan pages): departures, a journey
/// to or from it, sharing it. Asking and doing are apart, so a page can find the stop between the two.
/// </summary>
public static class StopActions
{
	/// <summary>Asks on <paramref name="dialogs"/> (a lent pane passes its host).</summary>
	public static async Task<StopAction> AskAsync(Page dialogs, string title)
	{
		IUiStrings strings = LocalizationService.Current.CurrentStrings;
		ExtrasStrings extras = strings.Extras;

		string? choice = await ChoiceSheet.AskAsync(dialogs, IconGlyph.MapPin, title, null,
			(IconGlyph.Clock, extras.MapStopDepartures), (IconGlyph.Flag, extras.MapJourneyToHere),
			(IconGlyph.ArrowRight, extras.MapJourneyFromHere), (IconGlyph.Share, extras.ShareStop));

		return choice == extras.MapStopDepartures ? StopAction.Departures
			: choice == extras.MapJourneyToHere ? StopAction.JourneyTo
			: choice == extras.MapJourneyFromHere ? StopAction.JourneyFrom
			: choice == extras.ShareStop ? StopAction.Share
			: StopAction.None;
	}

	/// <summary>Does it for <paramref name="page"/>, the one that shows the stop.</summary>
	public static Task RunAsync(StopAction action, Location stop, PanePage page, PlannerLauncher planner) =>
		action switch
		{
			StopAction.Departures => DeparturesAsync(stop, page),
			StopAction.JourneyTo => planner.ToAsync(stop),
			StopAction.JourneyFrom => PlannerLauncher.FromAsync(stop),
			StopAction.Share => StopSharePopup.ShowAsync(page.DialogPage, stop),
			_ => Task.CompletedTask
		};

	/// <summary>The departures of the stop, opened from the page that shows it.</summary>
	public static Task DeparturesAsync(Location stop, PanePage page) => Panes.GoToAsync(Routes.Departures,
		new ShellNavigationQueryParameters { [Routes.Stop] = stop }, page);
}
