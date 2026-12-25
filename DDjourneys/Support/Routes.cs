using Location = DDjourneys.Core.Models.Location;

namespace DDjourneys.Support;

/// <summary>Shell route names. Pages are registered as they are added.</summary>
public static class Routes
{
	public const string Plan = "plan";
	public const string PlaceSearch = "placesearch";
	public const string TargetIsFrom = "TargetIsFrom";
	public const string SelectedPlace = "SelectedPlace";
	public const string UseLocation = "UseLocation";
	public const string Query = "Query";
	public const string JourneyData = "JourneyData";
	public const string Results = "results";
	public const string Journey = "journey";
	public const string Settings = "settings";
	public const string Appearance = "appearance";
	public const string Tracked = "tracked";

	/// <summary>Query key: plan id of the followed journey to bring into view.</summary>
	public const string FocusPlan = "FocusPlan";
	public const string Expert = "expert";
	public const string Routing = "routing";

	/// <summary>The settings page for starting the app in input mode.</summary>
	public const string StartSettings = "startsettings";
	public const string Providers = "providers";
	public const string About = "about";
	public const string Departures = "departures";

	/// <summary>The fourth phone tab (see AppShell): the settings page, the hub of the pages behind the app's core.</summary>
	public const string More = "more";

	public const string Run = "run";
	public const string Disruptions = "disruptions";
	public const string Vehicles = "vehicles";

	/// <summary>The map page, and its query keys: a <c>MapScene</c> and the page title.</summary>
	public const string Map = "map";
	public const string NetworkMap = "networkmap";

	/// <summary>The VVO's interactive plans (fare zones, Dresden network); query key: a <c>ZonePlanTarget</c> (a journey's ends).</summary>
	public const string ZonePlan = "zoneplan";
	public const string ZonePlanTarget = "ZonePlanTarget";

	/// <summary>The Windows widget set-up page (registered on Windows only).</summary>
	public const string WidgetSetup = "widgetsetup";
	public const string WidgetId = "WidgetId";

	/// <summary>Reserved key of the map layer panel: the network map link row posts it when tapped.</summary>
	public const string NetworkMapLayer = "networkmap";

	public const string MapScene = "MapScene";
	public const string MapTitle = "MapTitle";

	/// <summary>Query key: the note the map page shows under its controls (the diversions of a line course).</summary>
	public const string MapNotice = "MapNotice";

	/// <summary>
	/// Query key: how the map page is used. <see cref="MapModePick"/> answers with a place like the place search
	/// (<see cref="SelectedPlace"/>, <see cref="TargetIsFrom"/>, <see cref="Target"/>); without a scene the map explores the stops around.
	/// </summary>
	public const string MapMode = "MapMode";
	public const string MapModePick = "pick";

	/// <summary>Query key: a <c>Location</c> the map opens centred on (instead of the device, the last stop, the provider's city).</summary>
	public const string MapAt = "MapAt";

	/// <summary>Query key: the stop (a <c>Location</c>) the explore map opens on, as if it had been tapped; a scene beside it only adds its markers.</summary>
	public const string MapStop = "MapStop";

	/// <summary>Query keys of the departures page: show arrivals (bool) and the time (DateTime, provider time).</summary>
	public const string BoardArrivals = "BoardArrivals";
	public const string BoardTime = "BoardTime";

	/// <summary>Query key: a <c>TrackTarget</c>, the one run the live vehicles page follows.</summary>
	public const string Track = "Track";

	/// <summary>Query key: a list of <c>TrackTarget</c>, the runs of a followed journey the live vehicles page follows together.</summary>
	public const string TrackSet = "TrackSet";

	/// <summary>Query key: line number(s) the live vehicles page opens with.</summary>
	public const string Line = "Line";

	/// <summary>
	/// Query key: what a place search is for when it is not the start or the destination
	/// (<see cref="TargetVia"/>, <see cref="TargetDepartures"/>). Answered with the chosen place under <see cref="SelectedPlace"/>.
	/// </summary>
	public const string Target = "Target";
	public const string TargetVia = "via";
	public const string TargetDepartures = "departures";

	/// <summary>The place search is for the home place (any stop, address or point of interest; not added to the recents).</summary>
	public const string TargetHome = "home";

	/// <summary>Query key: a stop (Location) the page is opened for.</summary>
	public const string Stop = "Stop";

	/// <summary>Query key: a departure (the run page).</summary>
	public const string DepartureData = "DepartureData";

	/// <summary>Query key: ids of route changes the disruptions page is limited to (comma separated).</summary>
	public const string ChangeIds = "ChangeIds";

	/// <summary>Query key: line name the disruptions page is filtered to.</summary>
	public const string LineName = "LineName";

	/// <summary>The detail page of one disruption or network notice, and its query key.</summary>
	public const string Disruption = "disruption";
	public const string DisruptionData = "DisruptionData";

	/// <summary>The query of a place search, or of the map in pick mode, for one purpose (none: the planner's ends).</summary>
	public static ShellNavigationQueryParameters Pick(string? target, bool isFrom = false, bool onMap = false)
	{
		ShellNavigationQueryParameters query = new() { [TargetIsFrom] = isFrom };

		if (target is not null) query[Target] = target;
		if (onMap) query[MapMode] = MapModePick;

		return query;
	}

	/// <summary>The answer of a place search or pick map: the chosen place, back to the page that asked.</summary>
	public static ShellNavigationQueryParameters Answer(Location place, bool isFrom, string? target) =>
		new() { [SelectedPlace] = place, [TargetIsFrom] = isFrom, [Target] = target ?? string.Empty };

	/// <summary>The journey start search's answer "my location": the planner locates (<see cref="UseLocation"/>).</summary>
	public static ShellNavigationQueryParameters AnswerLocation() => new() { [UseLocation] = true };

	/// <summary>The place a place search or pick map answered for this purpose; null for none or another purpose.</summary>
	public static Location? Picked(IDictionary<string, object> query, string target) =>
		query.TryGetValue(SelectedPlace, out object? picked) && picked is Location place
			&& query.TryGetValue(Target, out object? purpose) && Equals(purpose, target) ? place : null;
}