using System.Globalization;
using DDjourneys.Controls;
using DDjourneys.Core.Diagnostics;
using DDjourneys.Core.Mapping;
using DDjourneys.Core.Models;
using DDjourneys.Core.Providers;
using DDjourneys.Core.Providers.Vvo;
using DDjourneys.Core.Services;
using DDjourneys.Localization;
using DDjourneys.Support;
using Location = DDjourneys.Core.Models.Location;

namespace DDjourneys.Pages;

/// <summary>
/// A full-screen map. With a scene (journey, run) it shows that; without one it explores. Every map shows the stops
/// of the area in view (loaded again after each pan or zoom); a tapped stop is chosen: its platforms stand in for
/// the other stops, with departures and a journey to or from it, until something else is tapped. In pick mode (<see cref="Routes.MapModePick"/>) a tap answers the place search that opened it.
/// </summary>
public partial class MapPage : PanePage, IQueryAttributable
{
	/// <summary>Below this zoom the stops are too many to show; the page asks to zoom in.</summary>
	private const double MinStopZoom = 13;

	/// <summary>A stop closer than this to a scene marker is the same stop (the scene already draws it).</summary>
	private const double SameStopMeters = 30;

	private static readonly TimeSpan LocateWait = TimeSpan.FromSeconds(6);

	/// <summary>Metres from the provider's city from which on the device's position says nothing about its stops.</summary>
	private const double FarOff = 100_000;

	private readonly StopAreaService _areas;
	private readonly DeviceLocator _locator;
	private readonly LocationService _locations;
	private readonly ProviderRegistry _providers;
	private readonly PlaceStore _store;
	private readonly PlannerLauncher _planner;
	private readonly NetworkService _network;
	private readonly ParkingService _parking;
	private readonly SharedMobilityService _bikes;
	private readonly AppSettings _settings;
	private readonly StopPlatforms _platforms;

	private const string StopsLayer = "stops";
	private const string PlatformsLayer = "platforms";

	/// <summary>Metres per unit in the view a stop is chosen in (zoom 16).</summary>
	private const double ChosenScale = 0.75;
	private const string ZonesLayer = "zones";
	private const string ParkingLayer = "parking";
	private const string BikesLayer = "bikes";

	/// <summary>The vehicles standing free (Lime, MOBIbikes in the street): a second map layer of the bikes switch, from <see cref="SharedMinZoom"/> on.</summary>
	private const string SharedLayer = "shared";

	/// <summary>About two thousand vehicles in the city: drawn only where a street view makes them useful.</summary>
	private const double SharedMinZoom = 15;
	private const string VehiclesLayer = "vehicles";

	/// <summary>The map layer panel's link row for the network map (a reserved key, see <see cref="Routes.NetworkMapLayer"/>).</summary>
	private const string NetworkMapRow = Routes.NetworkMapLayer;

	private IReadOnlyList<TariffZoneShape> _zoneShapes = [];
	private ZoneMap? _zones;
	private bool _zonesPrepared;

	private readonly StaticLayer<ParkingSite> _parkingLayer = new(ParkingLayer, site => $"p:{site.Id}", "park & ride");
	private readonly StaticLayer<SharedStation> _stationLayer = new(BikesLayer, StationKey, "bike stations");
	private readonly StaticLayer<SharedVehicle> _sharedLayer = new(SharedLayer, SharedKey, "vehicles standing free");

	private bool _appeared;

	private readonly LiveVehicleLayer _vehicleLayer;
	private PageTimer? _vehicleTimer;

	private readonly Dictionary<string, Location> _stops = [];

	/// <summary>The stops of the area in view: what the map goes back to when no stop is chosen any more.</summary>
	private MapScene _stopsScene = MapScene.Empty;

	/// <summary>The stop that was tapped; while it is set, the map shows its platforms and no other stop.</summary>
	private Location? _chosen;

	/// <summary>The stop the page was opened on, from its departures.</summary>
	private Location? _opened;
	private MapScene _scene = MapScene.Empty;
	private CancellationTokenSource? _load;

	/// <summary>The area the stops layer was last loaded for (centre, radius in metres); null: ask again.</summary>
	private (double Latitude, double Longitude, double Radius)? _stopsCover;
	private string? _target;
	private bool _isFrom;
	private bool _pick;
	private bool _busy;
	private bool _centered;

	/// <summary>When the "me" marker was placed; null while there is none.</summary>
	private DateTimeOffset? _meAt;

	/// <summary>A word that stands in for the hint for a few seconds.</summary>
	private string? _note;
	private CancellationTokenSource? _noteEnds;

	/// <summary>The switches as this page's panel shows them; another map page may have changed the settings since.</summary>
	private readonly Dictionary<string, bool> _switches = [];

	/// <summary>How the zones were last sent: shown or not, and for a dark map or a light one.</summary>
	private (bool Shown, bool Dark)? _zonesSent;

	/// <summary>The map to explore or pick a place on, not one that shows a given scene.</summary>
	private bool _exploring;
	private Location? _at;
	private MapViewport? _viewport;

	/// <summary>The signs of the chosen stop at their exact places, and the scale they were last moved apart for.</summary>
	private MapScene? _signs;
	private double _signScale;
	private Dictionary<string, object>? _query;

	/// <summary>The provider the page last showed: a switch made while it was hidden (Settings over the tab) is caught up on return.</summary>
	private string? _providerShown;

	public MapPage(StopAreaService areas, DeviceLocator locator, LocationService locations,
		ProviderRegistry providers, PlaceStore store, PlannerLauncher planner, NetworkService network,
		ParkingService parking, SharedMobilityService bikes, VehicleStreamHub vehicleHub,
		AppSettings settings, StopPlatforms platforms, AreaEstimates estimates)
	{
		InitializeComponent();

		// The map's own buttons end at 206, on a low map at 116 in two columns (120 wide): lower still, it stands beside them.
		// Left of the two rows of buttons on a low map; under their one row on a very low one, beside the "i" (MapControls).
		// The control counts the free strip under the map, the buttons do not.
		Map.SizeChanged += (_, _) => LocateBox.Margin = Map.Height < 118 + MapView.StripHeight ? new Thickness(0, 0, 56, 40) : new Thickness(0, 0, Map.Height < 250 ? 124 : 10, 86);
		Motion.Prepare(this);

		_areas = areas;
		_locator = locator;
		_locations = locations;
		_providers = providers;
		_store = store;
		_planner = planner;
		_network = network;
		_parking = parking;
		_bikes = bikes;
		_vehicleLayer = new LiveVehicleLayer(vehicleHub, estimates);
		_settings = settings;
		_platforms = platforms;

		Map.ViewportChanged += OnViewportChanged;
		Map.MarkerTapped += OnMarkerTapped;
		Map.PointTapped += OnPointTapped;
		Map.LayersChanged += OnLayersChanged;
		Map.CoveredChanged += (_, covered) =>
		{
			_covered = covered;
			Hint.IsVisible = !covered && !string.IsNullOrEmpty(HintLabel.Text);
			ShowLocate();
		};

		Locate.Command = new AsyncCommand(LocateAsync);
		CloseStop.Clicked += (_, _) => EndChoice();
		ShareStop.Command = new AsyncCommand(() => AtStopAsync(StopAction.Share));
		StopDepartures.Command = new AsyncCommand(() => AtStopAsync(StopAction.Departures));
		StopTo.Command = new AsyncCommand(() => AtStopAsync(StopAction.JourneyTo));
		StopFrom.Command = new AsyncCommand(() => AtStopAsync(StopAction.JourneyFrom));
	}

	private static ExtrasStrings Strings => LocalizationService.Current.CurrentStrings.Extras;

	/// <summary>The scene, title and mode live in the page: a new instance gets the same query.</summary>
	protected internal override IDictionary<string, object>? RecreationQuery => _query;

	public void ApplyQueryAttributes(IDictionary<string, object> query)
	{
		_query = new Dictionary<string, object>(query);

		if (query.TryGetValue(Routes.MapTitle, out object? title) && title is string text && text.Length > 0)
		{
			Title = text;
		}

		if (query.TryGetValue(Routes.MapAt, out object? at) && at is Location centre)
		{
			_at = centre;
		}

		if (query.TryGetValue(Routes.MapStop, out object? opened) && opened is Location onStop)
		{
			_at = _opened = onStop;
		}

		if (query.TryGetValue(Routes.MapMode, out object? mode) && mode is Routes.MapModePick)
		{
			_pick = true;
			_isFrom = query.TryGetValue(Routes.TargetIsFrom, out object? from) && from is true;
			_target = query.TryGetValue(Routes.Target, out object? target) ? target as string : null;

			Title =
				_target == Routes.TargetDepartures ? Strings.MapPickStop : _isFrom
						? Strings.MapPickStart
						: Strings.MapPickEnd;
		}

		if (query.TryGetValue(Routes.MapScene, out object? value) && value is MapScene scene)
		{
			_scene = scene;
		}

		if (value is MapScene && _opened is null)
		{
			_ = Map.ShowAsync(_scene);
		}
		else
		{
			StartExploring();
		}

		// The diversions note of a line course (only line-course maps carry it).
		if (query.TryGetValue(Routes.MapNotice, out object? note) && note is Task<string?> notice) _ = ShowNoticeAsync(notice);

		UpdateHint(null);
	}

	private async Task ShowNoticeAsync(Task<string?> notice)
	{
		if (await notice is not { Length: > 0 } text) return;

		string[] notes = text.Split("\n\n", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

		NoticeBox.Expanded = _settings.ExpandNotices;
		NoticeBox.Texts = notes.Length > 1 ? notes : null;
		NoticeBox.Text = notes.Length > 0 ? notes[0] : text;
		Notice.IsVisible = _chosen is null;
	}

	protected override void OnAppearing()
	{
		base.OnAppearing();
		Motion.EnterPage(this);

		Theme.Changed += OnThemeChanged;
		_providers.SelectionChanged += OnProviderChanged;
		AppVisibility.Changed += OnVehicleWindowVisibility;
		Connectivity.Current.ConnectivityChanged += OnConnectivityChanged;

		// A tab root is never handed an empty query (Shell skips ApplyQueryAttributes then): no query is the explore map.
		if (_query is null)
		{
			_query = [];
			StartExploring();
			UpdateHint(null);
		}

		if (_providerShown is { } shown && shown != _providers.SelectedId)
		{
			OnProviderChanged(this, _providers.SelectedId);
		}

		_providerShown = _providers.SelectedId;

		_ = _zonesPrepared ? RefreshLayersAsync() : PrepareLayersAsync();
		_ = RenewMeAsync();

		// Leaving ended a request for the stops of this view.
		if (_viewport is { } viewport) _ = LoadStopsAsync(viewport);

		_appeared = true;

		// The live vehicles layer ticks like the Vehicles page: only while it is on, seen and in view.
		// The timer and its handler are made once; appearing again must not stack a second handler.
		if (_vehicleTimer is null)
		{
			_vehicleTimer = new PageTimer(Dispatcher, TimeSpan.FromSeconds(2), OnVehicleTick);
		}

		UpdateVehicleStream();
	}

	protected override void OnDisappearing()
	{
		Theme.Changed -= OnThemeChanged;
		_providers.SelectionChanged -= OnProviderChanged;
		AppVisibility.Changed -= OnVehicleWindowVisibility;
		Connectivity.Current.ConnectivityChanged -= OnConnectivityChanged;
		_appeared = false;
		_load?.Cancel();
		UpdateVehicleStream();
		base.OnDisappearing();
	}

	/// <summary>Centre: the device position, else the last stop viewed, else the central city of the provider.</summary>
	private void StartExploring()
	{
		if (_exploring) return;

		_exploring = true;
		_ = StartExploringAsync();
	}

	private async Task StartExploringAsync()
	{
		(double latitude, double longitude, int zoom, bool me) = await FindCentreAsync();

		_centered = true;
		ShowLocate();

		await ShowMeAsync(me ? (latitude, longitude) : null);
		await Map.SetModeAsync(explore: true, pick: _pick, latitude, longitude, zoom);

		if (_opened is { } stop)
		{
			await ChooseAsync(stop);
		}
	}

	/// <summary>The scene with the device at this position; the view stays.</summary>
	private Task ShowMeAsync((double Latitude, double Longitude)? me)
	{
		List<MapMarker> markers = [.. _scene.Markers.Where(marker => marker.Kind != MapMarkerKind.Me)];

		if (me is { } here)
		{
			markers.Add(new MapMarker("me", here.Latitude, here.Longitude, string.Empty, MapMarkerKind.Me));
			_meAt = DateTimeOffset.UtcNow;
		}

		_scene = new MapScene { Markers = markers, Fit = false };

		return Map.ShowAsync(_scene);
	}

	/// <summary>The locate button: the device's position, close up.</summary>
	private async Task LocateAsync()
	{
		using var cancel = new CancellationTokenSource(LocateWait);

		if (await WorkAsync(_locator.LocateAsync(cancel.Token)) is not { } here)
		{
			PlanStrings strings = LocalizationService.Current.CurrentStrings.Plan;

			ShowNote(_locator.Failure == DeviceLocationFailure.PermissionDenied ? strings.LocationPermissionDenied : strings.LocationUnavailable);

			return;
		}

		await ShowMeAsync(here);
		await Map.SetModeAsync(explore: true, pick: _pick, here.Latitude, here.Longitude, (int)Math.Max(_viewport?.Zoom ?? 0, 15));
	}

	/// <summary>Back on a map that has been left for a while: the device's marker moves to where it is now, the view stays. Never asks for the permission.</summary>
	private async Task RenewMeAsync()
	{
		if (_meAt is not { } at || DateTimeOffset.UtcNow - at < TimeSpan.FromMinutes(5)) return;

		try
		{
			if (await Permissions.CheckStatusAsync<Permissions.LocationWhenInUse>() != PermissionStatus.Granted) return;

			using var cancel = new CancellationTokenSource(LocateWait);

			if (await _locator.LocateAsync(cancel.Token) is { } here) await ShowMeAsync(here);
		}
		catch (Exception ex) { DiagnosticLog.Write($"[Map] position not renewed: {ex.Message}"); }
	}

	/// <summary>Shows that something is being asked for, as long as it takes.</summary>
	private async Task<T> WorkAsync<T>(Task<T> work)
	{
		Working.IsRunning = Working.IsVisible = true;

		try
		{
			return await work;
		}
		finally
		{
			Working.IsRunning = Working.IsVisible = false;
		}
	}

	private async void ShowNote(string text)
	{
		_noteEnds?.Cancel();
		_noteEnds = new CancellationTokenSource();
		_note = text;
		UpdateHint(_viewport);

		if (!await Quietly.DelayAsync(TimeSpan.FromSeconds(4), _noteEnds.Token)) return;

		_note = null;
		UpdateHint(_viewport);
	}

	private async Task<(double Latitude, double Longitude, int Zoom, bool Me)> FindCentreAsync()
	{
		// Asked for a place (by another app, or a place the user is looking at): there first.
		// Leaflet's zoom levels are one step wider.
		if (_at is { Latitude: { } atLat, Longitude: { } atLon }) return (atLat, atLon, MapAvailability.Engine == MapEngine.Leaflet ? 17 : 16, false);

		try
		{
			using var cancel = new CancellationTokenSource(LocateWait);

			// Far from the provider's region there is no stop to show: the map opens as if there were no position.
			if (await _locator.LocateAsync(cancel.Token, rough: true) is { } here && !IsFarOff(here.Latitude, here.Longitude))
			{
				return (here.Latitude, here.Longitude, _locator.IsCoarse ? 13 : 16, !_locator.IsCoarse);
			}
		}
		catch (Exception ex) { DiagnosticLog.Write($"[Map] position for the map failed: {ex.Message}"); }

		if (_store.Recents.FirstOrDefault(
				stop => stop.IsStation
					&& stop.Latitude is not null
					&& stop.Longitude is not null) is { } last)
		{
			return (last.Latitude!.Value, last.Longitude!.Value, 16, false);
		}

		if (_providers.Selected?.Center is { } city) return (city.Latitude, city.Longitude, city.Zoom, false);

		return (51.0504, 13.7373, 12, false);
	}

	private bool IsFarOff(double latitude, double longitude) =>
		_providers.Selected?.Center is { } city
			&& GeoMath.DistanceMeters(latitude, longitude, city.Latitude, city.Longitude) > FarOff;

	private void OnViewportChanged(object? sender, MapViewport viewport)
	{
		_viewport = viewport;

		UpdateHint(viewport);
		_ = ShowSignsAsync();

		// A viewport change never re-sends a static layer; it only looks whether the cached counts are stale,
		// which the services turn into one fetch per two minutes (parking) or one minute (bikes) at most.
		// The vehicles layer is told the view moved: the next tick sends what is around the new centre.
		_vehicleLayer.MarkDirty();

		if (_settings.MapParking)
		{
			_ = SendParkingAsync();
		}

		if (_settings.MapBikes)
		{
			_ = SendBikesAsync();
		}

		_ = LoadStopsAsync(viewport);
	}

	/// <summary>The network is back: what could not be loaded without it is asked for again.</summary>
	private void OnConnectivityChanged(object? sender, ConnectivityChangedEventArgs e) =>
		Dispatcher.Dispatch(
			() =>
			{
				if (e.NetworkAccess == NetworkAccess.None) return;

				if (_viewport is { } viewport) _ = LoadStopsAsync(viewport);

				_ = PrepareLayersAsync();
			});

	/// <summary>The stops of the view, unless they are there already.</summary>
	private async Task LoadStopsAsync(MapViewport viewport)
	{
		if (viewport.Zoom < MinStopZoom)
		{
			_load?.Cancel();
			_stops.Clear();
			_stopsCover = null;
			await ShowStopsAsync(MapScene.Empty);

			return;
		}

		// A request still under way was for another view; what is shown stays valid for its own area.
		_load?.Cancel();

		double radius = viewport.RadiusMeters();

		// A view inside the area the stops were last asked for shows them already: zooming in and short pans
		// ask nothing (every pan used to be one request and one re-sent layer).
		if (_stopsCover is { } cover
			&& GeoMath.DistanceMeters(cover.Latitude, cover.Longitude, viewport.Latitude, viewport.Longitude) + radius <= cover.Radius)
		{
			return;
		}

		var cancel = new CancellationTokenSource();
		_load = cancel;

		// Somewhat more than the view, so the next short pan is covered - but never across the 2000 m up to which a
		// TRIAS server answers one area query (beyond it the view is covered by many position queries).
		double asked = radius * 1.3;

		if (radius <= 2000 && asked > 2000)
		{
			asked = 2000;
		}

		Task<IReadOnlyList<NearbyStop>> Ask() => _areas.GetStopsAsync(viewport.Latitude, viewport.Longitude, (int)Math.Ceiling(asked), cancel.Token);

		try
		{
			IReadOnlyList<NearbyStop> found;

			try
			{
				found = await Ask();
			}
			catch (Exception ex) when (!cancel.IsCancellationRequested)
			{
				DiagnosticLog.Write($"[Map] stops for the view failed, once more: {ex.Message}");

				if (!await Quietly.DelayAsync(TimeSpan.FromSeconds(4), cancel.Token)) return;

				found = await Ask();
			}

			if (cancel.IsCancellationRequested) return;

			// A capped answer does not hold every stop of its area: it covers nothing but itself.
			_stopsCover = found.Count < StopAreaService.MaxStops ? (viewport.Latitude, viewport.Longitude, asked) : null;

			_stops.Clear();

			List<MapMarker> markers = [];

			foreach (NearbyStop nearby in found)
			{
				Location stop = nearby.Stop;

				if (stop.Latitude is not { } lat || stop.Longitude is not { } lon || IsInScene(lat, lon))
				{
					continue;
				}

				string id = KeyOf(stop);

				if (_stops.TryAdd(id, stop))
				{
					markers.Add(new MapMarker(id, lat, lon, string.Empty, MapMarkerKind.Stop, Title: stop.Name));
				}
			}

			DiagnosticLog.Write($"[Map] stops layer: {markers.Count} stops for the view at {viewport.Latitude:F5},{viewport.Longitude:F5} zoom {viewport.Zoom:F1}, radius {viewport.RadiusMeters():F0} m");

			await ShowStopsAsync(new MapScene { Markers = markers, Fit = false });
		}
		catch (OperationCanceledException) { }
		catch (Exception ex) { DiagnosticLog.Write($"[Map] stops for the view failed: {ex.Message}"); }
	}

	private static string KeyOf(Location stop) => stop.StopKey ?? stop.Id ?? $"{stop.Latitude:F5},{stop.Longitude:F5}";

	/// <summary>The stops of the area: kept up to date behind a chosen stop, so they are back at once.</summary>
	private Task ShowStopsAsync(MapScene stops)
	{
		_stopsScene = stops;

		return _chosen is null ? Map.SetLayerAsync(StopsLayer, stops) : Task.CompletedTask;
	}

	/// <summary>One stop alone on the map, close up, with its platforms, tracks and piers at their exact places as soon as they are known.</summary>
	private async Task ChooseAsync(Location stop)
	{
		try
		{
			_chosen = stop;
			StopName.Stop = stop.Name;
			StopName.Place = stop.Place;
			Notice.IsVisible = false;
			ShowLocate();
			StopCard.IsVisible = true;
			_ = Motion.RevealAsync(StopCard);

			string id = KeyOf(stop);

			await Map.SetLayerAsync(StopsLayer, new MapScene
			{
				Markers = (List<MapMarker>)[new(id, stop.Latitude ?? 0, stop.Longitude ?? 0, string.Empty, MapMarkerKind.Current)],
				Fit = false
			});
			await Map.FocusAsync(id);

			IReadOnlyList<StopPlatform> platforms = await _platforms.GetAsync(stop);

			DiagnosticLog.Write($"[Map] {platforms.Count} platforms of {stop.Name}");

			if (ReferenceEquals(_chosen, stop) && platforms.Count > 0)
			{
				// The dot was only where the stop is said to be: it goes, the signs stand where one really boards.
				_signs = MapScenes.FromPlatforms(platforms);
				_signScale = 0;

				await ShowSignsAsync();
				await Map.SetLayerAsync(StopsLayer, MapScene.Empty);
			}
		}
		catch (Exception ex) { DiagnosticLog.Write($"[Map] platforms of {stop.Name} failed: {ex.Message}"); }
	}

	/// <summary>The signs so that none covers another in this view: exact as soon as it is close enough.</summary>
	private Task ShowSignsAsync()
	{
		if (_signs is not { } signs) return Task.CompletedTask;

		// A stop is chosen from a closer view than the one still shown while the map moves there.
		double scale = Math.Min(_viewport is { } view && Map.Width > 0 ? view.MetersPerUnit(Map.Width) : ChosenScale, _signScale == 0 ? ChosenScale : double.MaxValue);

		if (Math.Abs(scale - _signScale) <= _signScale * 0.02) return Task.CompletedTask;

		_signScale = scale;

		return Map.SetLayerAsync(PlatformsLayer, new MapScene { Markers = MapSigns.Apart(signs.Markers, scale, Theme.TextFactor), Fit = false });
	}

	/// <summary>Something else was tapped: the platforms go, the other stops are back.</summary>
	private void EndChoice()
	{
		if (_chosen is null) return;

		_chosen = null;
		_signs = null;
		StopCard.IsVisible = false;
		ShowLocate();
		Notice.IsVisible = !string.IsNullOrEmpty(NoticeBox.Text);
		_ = Map.SetLayerAsync(PlatformsLayer, MapScene.Empty);
		_ = Map.SetLayerAsync(StopsLayer, _stopsScene);
	}

	/// <summary>The board the map was opened from is still behind it: back to that one, not a second one on top.</summary>
	private Task AtStopAsync(StopAction action) =>
		_chosen is not { } stop ? Task.CompletedTask
			: action == StopAction.Departures && ReferenceEquals(stop, _opened) ? Panes.ReturnAsync(this)
			: StopActions.RunAsync(action, stop, this, _planner);

	/// <summary>
	/// A theme change: the zones depend on light or dark (their fill strength); the markers' colours are
	/// theme references the map view resolves again when it re-sends its layers by itself.
	/// </summary>
	private void OnThemeChanged(object? sender, EventArgs e) =>
		Dispatcher.Dispatch(
			() =>
			{
				_ = SendZonesAsync();
				_vehicleLayer.MarkDirty();
			});

	/// <summary>Another provider: its stops and zones start over (a stop of the old provider must never be offered).</summary>
	private void OnProviderChanged(object? sender, string providerId) =>
		Dispatcher.Dispatch(
			() =>
			{
				_providerShown = providerId;
				_zoneShapes = [];
				_zones = null;
				_zonesSent = null;
				_zonesPrepared = false;
				_stops.Clear();
				_stopsCover = null;
				EndChoice();
				_vehicleLayer.Reset();
				_ = Map.SetLayerAsync(VehiclesLayer, MapScene.Empty);
				_ = Map.SetLayerAsync(ZonesLayer, MapScene.Empty);
				_ = ShowStopsAsync(MapScene.Empty);
				_ = PrepareLayersAsync();

				if (_viewport is { } viewport)
				{
					OnViewportChanged(this, viewport);
				}
			});

	private void OnLayersChanged(object? sender, IReadOnlyDictionary<string, bool> states)
	{
		// Every change arrives with all rows: only the one that differs from what the panel showed is acted on.
		bool Switched(string row, out bool on)
		{
			if (!states.TryGetValue(row, out on) || on == _switches.GetValueOrDefault(row)) return false;

			_switches[row] = on;

			return true;
		}

		if (Switched(ZonesLayer, out bool zones))
		{
			_settings.MapZones = zones;

			_ = SendZonesAsync();
		}

		if (Switched(ParkingLayer, out bool parking))
		{
			_settings.MapParking = parking;
			_ = SendParkingAsync();
		}

		if (Switched(BikesLayer, out bool bikes))
		{
			_settings.MapBikes = bikes;
			_ = SendBikesAsync();
			UpdateHint(_viewport);
		}

		if (Switched(VehiclesLayer, out bool vehicles))
		{
			_settings.MapVehicles = vehicles;

			if (!vehicles) ClearVehicles();

			UpdateVehicleStream();
		}

		if (states.TryGetValue(NetworkMapRow, out bool networkMap) && networkMap)
		{
			_ = NavigateAsync(Routes.NetworkMap, []);
		}
	}

	private void ClearVehicles()
	{
		_vehicleLayer.Reset();
		_ = Map.SetLayerAsync(VehiclesLayer, MapScene.Empty);
	}

	/// <summary>Back on the page: the panel in the language of now, and what another map page switched meanwhile.</summary>
	private async Task RefreshLayersAsync()
	{
		if (_switches.GetValueOrDefault(VehiclesLayer) && !_settings.MapVehicles) ClearVehicles();

		await Map.SetLayersAsync(Strings.MapLayers, LayerRows(zones: _zoneShapes.Count > 0));

		_ = SendZonesAsync();
		_ = SendParkingAsync();
		_ = SendBikesAsync();
	}

	/// <summary>
	/// The layer panel: the rows that do not depend on the provider's answer (the network map link, park &amp;
	/// ride) go out at once, so a slow or failed zones answer cannot hide them; the zones row joins when the
	/// shapes are known, and only where the provider publishes zone outlines at all.
	/// </summary>
	private async Task PrepareLayersAsync()
	{
		if (_zonesPrepared || !_exploring) return;

		_zonesPrepared = true;

		await Map.SetLayersAsync(Strings.MapLayers, LayerRows(zones: false));

		_ = SendParkingAsync();
		_ = SendBikesAsync();

		try
		{
			_zoneShapes = await Task.Run(() => _network.GetTariffZonesAsync());
		}
		catch (Exception ex)
		{
			_zonesPrepared = false;

			DiagnosticLog.Write($"[Map] tariff zones failed: {ex.Message}");

			return;
		}

		if (_zoneShapes.Count > 0)
		{
			await Map.SetLayersAsync(Strings.MapLayers, LayerRows(zones: true));
		}

		_ = SendZonesAsync();
	}

	/// <summary>The panel's rows: the switches (zones only where the provider has shapes), then the link to the network map.</summary>
	private List<MapView.MapLayerRow> LayerRows(bool zones)
	{
		ExtrasStrings strings = Strings;

		List<MapView.MapLayerRow> rows = [];

		if (zones)
		{
			rows.Add(new(ZonesLayer, strings.FareZones, _settings.MapZones));
		}

		rows.Add(new(ParkingLayer, strings.MapParking, _settings.MapParking));
		rows.Add(new(BikesLayer, strings.MapBikes, _settings.MapBikes));
		rows.Add(new(VehiclesLayer, strings.MapVehicles, _settings.MapVehicles));
		rows.Add(new(NetworkMapRow, strings.NetworkMap, Checked: false, Link: true));

		foreach (MapView.MapLayerRow row in rows) _switches[row.Id] = row.Checked;

		return rows;
	}

	/// <summary>
	/// The zones layer: sent when the switch is on, cleared when it is off - never on pan or zoom. Its borders are
	/// worked out the first time it is shown, off the UI thread.
	/// </summary>
	private async Task SendZonesAsync()
	{
		(bool Shown, bool Dark) wanted = (_settings.MapZones, Theme.IsDark);

		if (!_zonesPrepared || _zoneShapes.Count == 0 || _zonesSent == wanted || (!wanted.Shown && _zonesSent is null)) return;

		if (_settings.MapZones && _zones is null)
		{
			IReadOnlyList<TariffZoneShape> shapes = _zoneShapes;
			ZoneMap built = await Task.Run(() => ZoneMap.Build(shapes, MapScenes.ZoneHues));

			// Another provider meanwhile.
			if (!ReferenceEquals(shapes, _zoneShapes)) return;

			_zones = built;
		}

		_zonesSent = (_settings.MapZones, Theme.IsDark);

		await Map.SetLayerAsync(ZonesLayer,
			_settings.MapZones && _zones is { } zones ? MapScenes.Zones(zones, Theme.IsDark) : MapScene.Empty);
	}

	/// <summary>
	/// The park &amp; ride layer: the whole list in one send, when the switch turns on or the counts changed - never per pan or zoom (the service's two-minute cache turns a viewport change into one
	/// background fetch per two minutes at most).
	/// </summary>
	private async Task SendParkingAsync()
	{
		if (!_exploring) return;

		if (!_settings.MapParking)
		{
			_parkingLayer.Clear(Map);
			return;
		}

		ExtrasStrings strings = Strings;
		await _parkingLayer.SendAsync(Map, () => _settings.MapParking, () => _parking.GetSitesAsync(), site => new MapMarker($"p:{site.Id}",
			site.Lat, site.Lon, site.HasLive && site.Total > 0
				? string.Format(CultureInfo.CurrentCulture, strings.ParkingShort, site.Free)
				: site.Name,
			MapMarkerKind.Parking, MapScenes.ParkingColor(site), $"{site.Name} · {ParkingText(site)}",
			site.LiveAt is { } liveAt
				? string.Format(CultureInfo.CurrentCulture, strings.ParkingUpdated, AgeText(liveAt))
				: null));
	}

	/// <summary>"12 of 47 free" with a live count; "47 spaces · no live count" without one; "no live count" knowing nothing.</summary>
	private static string ParkingText(ParkingSite site)
	{
		ExtrasStrings strings = Strings;

		return site.HasLive && site.Total > 0
			? string.Format(CultureInfo.CurrentCulture, strings.ParkingCounts, site.Free, site.Total)
			: site.Total > 0
				? $"{Format.Count(strings.ParkingSpaces, site.Total)} · {strings.LiveCountMissing}"
				: strings.LiveCountMissing;
	}

	/// <summary>How long ago a live count was taken, as text for the info line.</summary>
	private static string AgeText(DateTimeOffset at)
	{
		ExtrasStrings strings = Strings;
		double minutes = Math.Max(0, (DateTimeOffset.UtcNow - at).TotalMinutes);

		return minutes < 90
			? string.Format(CultureInfo.CurrentCulture, strings.LiveMinutesAgo, (int)Math.Round(minutes))
			: string.Format(CultureInfo.CurrentCulture, strings.LiveHoursAgo, (int)Math.Round(minutes / 60));
	}

	/// <summary>
	/// The two things to do at a park &amp; ride site: the departures of the stop nearest to it, or a journey that
	/// starts there (the planner resolves the position, so it needs a place, not a bare coordinate).
	/// </summary>
	private async Task OfferParkingAsync(ParkingSite site)
	{
		ExtrasStrings strings = Strings;

		string detail =
			ParkingText(site) + (site.LiveAt is { } liveAt
					? $" · {string.Format(CultureInfo.CurrentCulture, strings.ParkingUpdated, AgeText(liveAt))}"
					: string.Empty);

		string? choice = await ChoiceSheet.AskAsync(DialogPage, IconGlyph.MapPin, site.Name, detail,
			(IconGlyph.Clock, strings.MapStopDepartures), (IconGlyph.ArrowRight, strings.MapJourneyFromHere));

		if (choice == strings.MapStopDepartures)
		{
			Location? stop = await PlaceNearAsync(site.Lat, site.Lon);

			if (stop is null)
			{
				await NothingHereAsync();

				return;
			}

			await StopActions.DeparturesAsync(stop, this);
		}
		else if (choice == strings.MapJourneyFromHere)
		{
			Location? from = await PlaceNearAsync(site.Lat, site.Lon);

			if (from is null)
			{
				await NothingHereAsync();

				return;
			}

			await PlannerLauncher.FromAsync(from);
		}
	}

	/// <summary>
	/// The bikes switch: two map layers, each sent whole when the switch turns on or the counts changed
	/// - never per pan or zoom (the service keeps the skeleton for an hour and the counts for a minute at
	/// most). The stations (MOBIpunkte square, virtual stations dashed, the bikes there as a badge) from the city
	/// view on; the vehicles standing free only from <see cref="SharedMinZoom"/> on, and not
	/// loaded before (the map culls them to the view).
	/// </summary>
	private async Task SendBikesAsync()
	{
		if (!_exploring) return;

		if (!_settings.MapBikes)
		{
			_stationLayer.Clear(Map);
			_sharedLayer.Clear(Map);
			return;
		}

		Task stations =
			_stationLayer.SendAsync(Map, () => _settings.MapBikes, () => _bikes.GetStationsAsync(), station => new MapMarker(StationKey(station),
				station.Lat, station.Lon,
				station.HasStatus ? station.Bikes.ToString(CultureInfo.InvariantCulture) : string.Empty,
				station.IsVirtual ? MapMarkerKind.Bike : MapMarkerKind.Dock, MapScenes.BikeColor(station),
				$"{station.Name} · {BikesText(station)}",
				station.UpdatedAt is { } reported
					? string.Format(CultureInfo.CurrentCulture, Strings.ParkingUpdated, AgeText(reported))
					: null));

		if (_viewport is { Zoom: >= SharedMinZoom })
		{
			await _sharedLayer.SendAsync(Map, () => _settings.MapBikes, () => _bikes.GetVehiclesAsync(), vehicle => new MapMarker(SharedKey(vehicle),
				vehicle.Lat, vehicle.Lon, vehicle.Kind == SharedKind.Scooter ? "s" : "b", MapMarkerKind.Shared,
				MapScenes.SharedColor(vehicle.OperatorId), SharedText(vehicle)), SharedMinZoom);
		}

		await stations;
	}

	/// <summary>
	/// One static layer of the explore map (park &amp; ride, bike stations, vehicles standing free) and what it last
	/// sent: the service hands out the same list while its cache holds, so an unchanged list is told apart by reference,
	/// without building or comparing JSON. <see cref="Items"/> answers a marker tap.
	/// </summary>
	private sealed class StaticLayer<T>(string id, Func<T, string> key, string what) where T : class
	{
		private IReadOnlyList<T>? _source;

		public Dictionary<string, T> Items { get; } = [];

		public void Clear(MapView map)
		{
			Items.Clear();
			_source = null;
			_ = map.SetLayerAsync(id, MapScene.Empty);
		}

		/// <summary>Sends what <paramref name="fetch"/> answers, unless the layer was switched off meanwhile.</summary>
		public async Task SendAsync(MapView map, Func<bool> wanted, Func<Task<IReadOnlyList<T>>> fetch, Func<T, MapMarker> marker,
			double? minZoom = null)
		{
			try
			{
				IReadOnlyList<T> items = await fetch();

				if (!wanted() || ReferenceEquals(items, _source)) return;

				MapScene layer =
					new() { Fit = false, MinZoom = minZoom, Markers = (List<MapMarker>)[.. items.Select(marker)] };

				_source = items;
				Items.Clear();

				foreach (T item in items)
				{
					Items[key(item)] = item;
				}

				await map.SetLayerAsync(id, layer);
			}
			catch (Exception ex) { DiagnosticLog.Write($"[Map] {what} failed: {ex.Message}"); }
		}
	}

	private static string StationKey(SharedStation station) => $"b:{station.OperatorId}:{station.StationId}";

	private static string SharedKey(SharedVehicle vehicle) => $"s:{vehicle.OperatorId}:{vehicle.Id}";

	/// <summary>What a station has: "3 bikes available, 1 of them cargo bikes · 5 free docks", or that nobody knows.</summary>
	private static string BikesText(SharedStation station)
	{
		ExtrasStrings strings = Strings;

		if (!station.HasStatus) return strings.LiveCountMissing;

		var parts = new List<string>
		{
			station.Bikes > 0
				? Format.Count(strings.BikesCounts, station.Bikes)
					+ (station.EBikes > 0 ? ", " + string.Format(CultureInfo.CurrentCulture, strings.BikesEBikes, station.EBikes) : string.Empty)
					+ (station.CargoBikes > 0 ? ", " + string.Format(CultureInfo.CurrentCulture, strings.BikesCargo, station.CargoBikes) : string.Empty)
				: strings.BikesEmpty
		};

		if (station.Docks is { } docks)
		{
			parts.Add(Format.Count(strings.BikesDocks, docks));
		}

		return string.Join(" · ", parts);
	}

	/// <summary>"Lime · E-bike · 16 km range".</summary>
	private static string SharedText(SharedVehicle vehicle)
	{
		ExtrasStrings strings = Strings;

		string kind = vehicle.Kind switch
		{
			SharedKind.EBike => strings.SharedEBike,
			SharedKind.CargoBike => strings.SharedCargo,
			SharedKind.Scooter => strings.SharedScooter,
			_ => strings.SharedBike
		};

		return vehicle.RangeMeters is { } range
			? $"{vehicle.Operator} · {kind} · {string.Format(CultureInfo.CurrentCulture, strings.SharedRange, Math.Max(1, (int)Math.Round(range / 1000d)))}"
			: $"{vehicle.Operator} · {kind}";
	}

	/// <summary>
	/// A bike station: what it is (a MOBIpunkt with docks or a virtual station), what it has, and the two things to
	/// do - go there, or rent in the operator's app (Nextbike's own on Android, its store page when missing).
	/// </summary>
	private async Task OfferBikesAsync(SharedStation station)
	{
		ExtrasStrings strings = Strings;

		var parts = new List<string>
		{
			station.IsVirtual ? strings.BikesVirtualStation : strings.BikesDockStation,
			BikesText(station)
		};

		if (station.UpdatedAt is { } reported)
		{
			parts.Add(string.Format(CultureInfo.CurrentCulture, strings.ParkingUpdated, AgeText(reported)));
		}

		await OfferRentalAsync(
			$"{station.Operator} · {station.Name}", string.Join(" · ", parts), station.Lat, station.Lon, station.Operator, station.AppUri, station.AppPackage,
			station.WebUri ?? station.Website);
	}

	private Task OfferSharedAsync(SharedVehicle vehicle) => OfferRentalAsync(SharedText(vehicle), null, vehicle.Lat,
		vehicle.Lon, vehicle.Operator, vehicle.AppUri, vehicle.AppPackage, vehicle.WebUri ?? vehicle.Website);

	private async Task OfferRentalAsync(string title, string? detail, double latitude, double longitude, string operatorName, Uri? link, string? package, Uri? web)
	{
		ExtrasStrings strings = Strings;
		string rent = string.Format(CultureInfo.CurrentCulture, strings.BikesOpenApp, operatorName);
		List<(IconGlyph, string)> rows = [(IconGlyph.Flag, strings.MapJourneyToHere)];

		if (link is not null || package is not null || web is not null) rows.Add((IconGlyph.External, rent));

		string? choice = await ChoiceSheet.AskAsync(DialogPage, IconGlyph.Bike, title, detail, [.. rows]);

		if (choice == strings.MapJourneyToHere)
		{
			Location? to = await PlaceNearAsync(latitude, longitude);

			if (to is null)
			{
				await NothingHereAsync();

				return;
			}

			await _planner.ToAsync(to);
		}
		else if (choice == rent)
		{
			await RentalApps.OpenAsync(link, package, web);
		}
	}

	/// <summary>The address at the position (not when only a stop will do), else the stop nearest to it.</summary>
	private Task<Location?> PlaceNearAsync(double latitude, double longitude, bool stopOnly = false) => WorkAsync(FindPlaceAsync(latitude, longitude, stopOnly));

	private async Task<Location?> FindPlaceAsync(double latitude, double longitude, bool stopOnly)
	{
		Location? place = stopOnly ? null : await _locations.ResolveAddressAsync(latitude, longitude, timeout: LocateWait);

		if (place is null)
		{
			IReadOnlyList<Location> near =
				await _locations.SearchByCoordinatesAsync(latitude, longitude, timeout: LocateWait);

			place = near.FirstOrDefault(candidate => candidate.IsStation) ?? (near.Count > 0 ? near[0] : null);
		}

		return place;
	}

	private Task NothingHereAsync() => DisplayAlertAsync(Title, Strings.MapNothingHere,
		LocalizationService.Current.CurrentStrings.Common.Ok);

	/// <summary>A stop the scene already draws is the same stop: its own markers count, the knots of a line course
	/// as much as the stop rings of a journey (without the knots, a line map drew two spots on every stop).</summary>
	private bool IsInScene(double latitude, double longitude) =>
		_scene.Markers.Any(
			marker => marker.Kind is MapMarkerKind.Stop or MapMarkerKind.Knot or MapMarkerKind.Current or MapMarkerKind.Start or MapMarkerKind.End
				&& GeoMath.DistanceMeters(latitude, longitude, marker.Latitude, marker.Longitude) < SameStopMeters);

	/// <summary>The map's own panel, its sources or a popup are open: the hint and the location button give way.</summary>
	private bool _covered;

	private void ShowLocate() => LocateBox.IsVisible = _exploring && _centered && _chosen is null && !_covered;

	private void UpdateHint(MapViewport? viewport)
	{
		string? text =
			_note is not null ? _note
			// A journey is on the map: it is what one came for, and its hint lay on the names of its ends.
			: viewport is { Zoom: < MinStopZoom } ? _scene.Markers.Any(marker => marker.Kind == MapMarkerKind.Start) ? null : Strings.MapZoomHint : _pick && _centered
					? Strings.MapPickHint
					: _exploring && _settings.MapBikes && viewport is { Zoom: < SharedMinZoom }
						? Strings.MapSharedZoomHint
						: null;

		HintLabel.Text = text;
		Hint.IsVisible = !_covered && text is not null;
	}

	/// <summary>A hidden or minimised window has no use for live positions: the stream pauses and resumes with it.</summary>
	private void OnVehicleWindowVisibility(object? sender, EventArgs e) =>
		Dispatcher.Dispatch(UpdateVehicleStream);

	/// <summary>
	/// The one rule for the vehicles stream and its tick: they run while the layer is switched on AND the page
	/// is on screen AND its own content is in view AND the window is shown - and in no other case.
	/// </summary>
	private void UpdateVehicleStream()
	{
		bool wanted = _settings.MapVehicles && _appeared && IsOwnVisible && AppVisibility.IsShown;

		if (wanted)
		{
			_vehicleLayer.Start();
			_vehicleTimer?.Start();
		}
		else
		{
			_vehicleLayer.Pause();
			_vehicleTimer?.Stop();
		}
	}

	/// <summary>A wide window can hide the map behind deeper panes of its own chain, without the page being left.</summary>
	protected override void OnOwnVisibility(bool shown)
	{
		base.OnOwnVisibility(shown);

		UpdateVehicleStream();
	}

	protected override void OnRetired()
	{
		_vehicleLayer.Dispose();

		base.OnRetired();
	}

	protected override void OnLeftForGood()
	{
		_vehicleLayer.Dispose();

		base.OnLeftForGood();
	}

	/// <summary>The live vehicles layer's tick: publish when something new arrived and the map is looked at.</summary>
	private void OnVehicleTick()
	{
		// TRIAS knows a run only by a reference of its day: too many requests for a whole view.
		if (_providers.SelectedId == VvoProviderInfo.Id) _vehicleLayer.Estimate(_viewport, _stops.Values);

		if (_vehicleLayer.Publish(_viewport, Theme.IsDark) is { } scene)
		{
			_ = Map.SetLayerAsync(VehiclesLayer, scene);
		}
	}

	/// <summary>What to do at a vehicle: its line on the live page, and its ride where that is known (a reported position does not say which one it is).</summary>
	private async Task OfferVehicleAsync(LiveVehicle vehicle)
	{
		ExtrasStrings strings = Strings;

		string source = !vehicle.IsEstimated ? string.Format(CultureInfo.CurrentCulture, strings.VehicleSeen, AgeText(vehicle.Time))
			: vehicle.NextStop is { Length: > 0 } stop ? $"{strings.LiveSourceEstimated} · {string.Format(CultureInfo.CurrentCulture, LocalizationService.Current.CurrentStrings.Tracking.NextStop, stop)}"
			: strings.LiveSourceEstimated;

		string detail = string.Join(" · ", new[] { MapScenes.DelayText(vehicle.Delay), source }.Where(text => text.Length > 0));

		List<(IconGlyph Glyph, string Text)> choices = [(IconGlyph.Pulse, strings.VehicleFollowLine)];

		if (vehicle.Departure is not null) choices.Insert(0, (IconGlyph.Bus, strings.VehicleShowRide));

		string? choice = await ChoiceSheet.AskAsync(DialogPage, IconGlyph.Bus, MapScenes.VehicleTitle(vehicle), detail, [.. choices]);

		if (choice == strings.VehicleShowRide && vehicle.Departure is { } departure)
		{
			await Panes.GoToAsync(Routes.Run, new ShellNavigationQueryParameters { [Routes.DepartureData] = departure }, this);
		}
		else if (choice == strings.VehicleFollowLine)
		{
			await Panes.GoToAsync(
				Routes.Vehicles,
				new ShellNavigationQueryParameters
				{
					[Routes.Line] = vehicle.Name
				},
				this);
		}
	}

	private async void OnMarkerTapped(object? sender, string id)
	{
		if (_busy) return;

		_busy = true;

		try
		{
			// In pick mode only a stop is an answer; everything else is just decoration.
			if (_pick)
			{
				if (_stops.TryGetValue(id, out Location? picked))
				{
					await ReturnAsync(picked);
				}

				return;
			}

			// The chosen stop and its platforms are what is being looked at; anything else ends that.
			if (id.StartsWith(MapScenes.PlatformPrefix, StringComparison.Ordinal) || (_chosen is { } chosen && KeyOf(chosen) == id)) return;

			EndChoice();

			if (_stops.TryGetValue(id, out Location? stop))
			{
				_ = ChooseAsync(stop);
			}
			else if (_parkingLayer.Items.TryGetValue(id, out ParkingSite? site))
			{
				await OfferParkingAsync(site);
			}
			else if (_stationLayer.Items.TryGetValue(id, out SharedStation? station))
			{
				await OfferBikesAsync(station);
			}
			else if (_sharedLayer.Items.TryGetValue(id, out SharedVehicle? shared))
			{
				await OfferSharedAsync(shared);
			}
			else if (_vehicleLayer.TryGet(id, out LiveVehicle vehicle))
			{
				await OfferVehicleAsync(vehicle);
			}
		}
		catch (Exception ex) { DiagnosticLog.Write($"[Map] marker tap failed: {ex}"); }
		finally
		{
			_busy = false;
		}
	}

	/// <summary>A tap beside every marker lets go of the chosen stop. In pick mode the point becomes an address (journeys) or the nearest stop, and is confirmed once.</summary>
	private async void OnPointTapped(object? sender, (double Latitude, double Longitude) point)
	{
		if (!_pick)
		{
			EndChoice();

			return;
		}

		if (_busy) return;

		_busy = true;

		try
		{
			Location? place = await PlaceNearAsync(point.Latitude, point.Longitude, stopOnly: _target == Routes.TargetDepartures);

			if (place is null)
			{
				await NothingHereAsync();

				return;
			}

			if (await DisplayAlertAsync(place.Name, place.Place, Strings.MapUsePlace,
				LocalizationService.Current.CurrentStrings.Common.Cancel))
			{
				await ReturnAsync(place);
			}
		}
		catch (Exception ex) { DiagnosticLog.Write($"[Map] point tap failed: {ex}"); }
		finally
		{
			_busy = false;
		}
	}

	private Task ReturnAsync(Location place) => Panes.ReturnAsync(this, Routes.Answer(place, _isFrom, _target));
}
