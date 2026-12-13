using DDjourneys.Core.Diagnostics;
using System.Collections.ObjectModel;
using System.Globalization;
using DDjourneys.Controls;
using DDjourneys.Core.Models;
using DDjourneys.Core.Providers;
using DDjourneys.Core.Providers.Abstractions;
using DDjourneys.Core.Services;
using DDjourneys.Core.Storage;
using DDjourneys.Localization;
using DDjourneys.Support;
using Location = DDjourneys.Core.Models.Location;

namespace DDjourneys.Pages;

/// <summary>
/// Departure monitor: what leaves (or arrives at) a stop, optionally at another time, with the lines of the
/// stop, the tariff zone and the stops near the passenger.
/// </summary>
public sealed partial class DeparturesViewModel : DisposableViewModel
{
	private const int NearbyRadius = 600;

	/// <summary>Nearby rows that preview their next departures per pass (a request cap; the nearest first).</summary>
	private const int NearbyPreviewStops = 8;

	/// <summary>Departures a nearby row previews when expanded (one when collapsed).</summary>
	private const int NearbyPreviewRows = 3;

	private readonly DepartureService _departures;
	private readonly LineCourseService _lineCourses;
	private readonly NetworkService _network;
	private readonly OpenDataService _openData;
	private readonly LocationService _locations;
	private readonly DeviceLocator _locator;
	private readonly PlaceStore _store;
	private readonly AppSettings _settings;
	private readonly LocalizationService _localization;
	private readonly ProviderRegistry _providers;

	private DateTime _when;
	private bool _syncing;
	private bool _isNow = true;
	private bool _linesLoaded;
	private Location? _accessibilityFor;
	private bool _servicePointsLoaded;
	private (double Latitude, double Longitude)? _here;
	private IReadOnlyList<Departure> _current = [];
	private CancellationTokenSource? _refresh;

	/// <summary>The fetch whose wait the kept board of the stop bridges (shown instantly, replaced by the answer).</summary>
	private CancellationTokenSource? _previewFor;
	private CancellationTokenSource? _info;
	private CancellationTokenSource? _previews;

	// The board filter: the lines picked in the chip row (their keys, see BoardFilter.LineKey) and the
	// cancelled toggle below them. Nothing is picked by default: the board looks exactly as it came.
	private readonly HashSet<string> _selectedLines = new(StringComparer.Ordinal);

	public DeparturesViewModel(
		DepartureService departures,
		LineCourseService lineCourses,
		NetworkService network,
		OpenDataService openData,
		LocationService locations,
		DeviceLocator locator,
		PlaceStore store,
		AppSettings settings,
		ProviderRegistry providers)
	{
		ArgumentNullException.ThrowIfNull(providers);

		ArgumentNullException.ThrowIfNull(departures);
		ArgumentNullException.ThrowIfNull(lineCourses);
		ArgumentNullException.ThrowIfNull(network);
		ArgumentNullException.ThrowIfNull(openData);
		ArgumentNullException.ThrowIfNull(locations);
		ArgumentNullException.ThrowIfNull(locator);
		ArgumentNullException.ThrowIfNull(store);
		ArgumentNullException.ThrowIfNull(settings);

		_departures = departures;
		_lineCourses = lineCourses;
		_network = network;
		_openData = openData;
		_locations = locations;
		_locator = locator;
		_store = store;
		_settings = settings;
		_localization = LocalizationService.Current;
		_providers = providers;
		_when = Format.NowLocal();

		ListenToLocalization(
			_localization,
			OnLocalizationChanged);

		Subscribe(
			() => providers.SelectionChanged += OnProviderChanged,
			() => providers.SelectionChanged -= OnProviderChanged);

		Subscribe(
			() => ModeColorSet.Changed += OnModeColorSetChanged,
			() => ModeColorSet.Changed -= OnModeColorSetChanged);

		Subscribe(
			() => SimpleMode.Changed += OnSimpleModeChanged,
			() => SimpleMode.Changed -= OnSimpleModeChanged);

		PickStopCommand =
			new AsyncCommand(
				() => OpenPlaceSearch is { } open
					? open()
					: Task.CompletedTask);

		RefreshCommand =
			new AsyncCommand(
				() => RefreshAsync());

		LocateCommand =
			new AsyncCommand(
				LocateAsync,
				() => !IsLocating);

		SelectStopCommand =
			new Command<Location>(
				stop =>
				{
					if (stop is not null)
					{
						SetStop(stop);
					}
				});

		SelectNearbyCommand =
			new Command<NearbyRow>(
				row =>
				{
					if (row is not null)
					{
						SetStop(row.Stop);
					}
				});

		DepartCommand =
			new Command(
				() => SetMode(false));

		ArriveCommand =
			new Command(
				() => SetMode(true));

		NowCommand =
			new Command(
				SetNow);

		OpenRunCommand =
			new AsyncCommand<DepartureRow>(
				row => row is not null && OpenRun is { } open
					? open(row.Departure)
					: Task.CompletedTask);

		OpenChangesCommand =
			new AsyncCommand<DepartureRow>(
				row => row is not null && OpenChanges is { } open
					? open(row.Departure)
					: Task.CompletedTask);

		ToggleLinesCommand =
			new AsyncCommand(
				ToggleLinesAsync);

		ToggleAccessibilityCommand =
			new AsyncCommand(
				ToggleAccessibilityAsync);

		ToggleServicePointsCommand =
			new AsyncCommand(
				ToggleServicePointsAsync);

		OpenServicePointCommand =
			new AsyncCommand<ServicePointRow>(
				OpenServicePointAsync);

		OpenMapCommand =
			new AsyncCommand(
				OpenMapAsync);

		OpenLineMapCommand =
			new AsyncCommand<StopLineRow>(
				row => row is not null && Stop is not null
					? OpenLineMapAsync(row)
					: Task.CompletedTask);

		ClearLineFilterCommand =
			new Command(ClearLineFilter);

		ToggleCancelledCommand =
			new Command(
				() => ShowCancelled = !ShowCancelled);

		ExpandNearbyCommand =
			new Command<NearbyRow>(
				row =>
				{
					if (row is not null)
					{
						row.IsExpanded = !row.IsExpanded;
					}
				});

		RefreshQuickPicks();
	}

	public Func<Task>? OpenPlaceSearch { get; set; }

	public Func<Departure, Task>? OpenRun { get; set; }

	/// <summary>Opens the disruptions of the departure's line.</summary>
	public Func<Departure, Task>? OpenChanges { get; set; }

	public AsyncCommand PickStopCommand { get; }

	public AsyncCommand RefreshCommand { get; }

	public AsyncCommand LocateCommand { get; }

	public Command<Location> SelectStopCommand { get; }

	public Command<NearbyRow> SelectNearbyCommand { get; }

	public Command DepartCommand { get; }

	public Command ArriveCommand { get; }

	public Command NowCommand { get; }

	public AsyncCommand<DepartureRow> OpenRunCommand { get; }

	public AsyncCommand<DepartureRow> OpenChangesCommand { get; }

	public AsyncCommand ToggleLinesCommand { get; }

	public AsyncCommand ToggleAccessibilityCommand { get; }

	public AsyncCommand ToggleServicePointsCommand { get; }

	public AsyncCommand<ServicePointRow> OpenServicePointCommand { get; }

	/// <summary>Shows the stop, the stops near the passenger and the service points on a map.</summary>
	public AsyncCommand OpenMapCommand { get; }

	/// <summary>Shows the course of the whole line on the map (both directions when they can be told apart).</summary>
	public AsyncCommand<StopLineRow> OpenLineMapCommand { get; }

	/// <summary>Every line again: clears the line pick.</summary>
	public Command ClearLineFilterCommand { get; }

	/// <summary>Shows the cancelled rows (hidden by default; shown struck-through).</summary>
	public Command ToggleCancelledCommand { get; }

	/// <summary>Expands a nearby row's preview from one departure to three.</summary>
	public Command<NearbyRow> ExpandNearbyCommand { get; }

	public ObservableCollection<AccessRow> Accessibility { get; } = [];

	public ObservableCollection<ServicePointRow> ServicePoints { get; } = [];

	public ObservableCollection<DepartureRow> Rows { get; } = [];

	public ObservableCollection<NearbyRow> Nearby { get; } = [];

	public ObservableCollection<StopLineRow> Lines { get; } = [];

	/// <summary>The lines of the stop as filter chips above the board (see <see cref="ShowLineFilter"/>).</summary>
	public ObservableCollection<LineFilterChip> LineChips { get; } = [];

	public ObservableCollection<Location> QuickPicks { get; } = [];

	public Location? Stop
	{
		get;

		private set
		{
			if (SetProperty(ref field, value))
			{
				OnPropertyChanged(nameof(StopName));
				OnPropertyChanged(nameof(StopPlace));
				OnPropertyChanged(nameof(HasStop));
				OnPropertyChanged(nameof(NoStop));
				OnPropertyChanged(nameof(ShowQuickPicks));
				OnPropertyChanged(nameof(ShowLineFilter));
			}
		}
	}

	public bool HasStop =>
		Stop is not null;

	public bool NoStop =>
		Stop is null;

	public string StopName =>
		Stop?.Name
		?? _localization.CurrentStrings.Departures.ChooseStop;

	public string? StopPlace =>
		Stop is null
			? null
			: StopLabel.PlaceFor(
				Stop.Name,
				Stop.Place);

	public bool IsArrival
	{
		get;

		private set
		{
			if (SetProperty(ref field, value))
			{
				OnPropertyChanged(nameof(IsDeparture));
			}
		}
	}

	public bool IsDeparture =>
		!IsArrival;

	public bool IsNow
	{
		get => _isNow;

		private set
		{
			if (SetProperty(ref _isNow, value))
			{
				OnPropertyChanged(nameof(IsNotNow));
			}
		}
	}

	public bool IsNotNow =>
		!IsNow;

	public DateTime Date
	{
		get => _when.Date;

		set
		{
			if (_syncing || value.Date == _when.Date)
			{
				return;
			}

			_when = value.Date + _when.TimeOfDay;
			WhenChanged();
		}
	}

	public TimeSpan Time
	{
		get => new(_when.Hour, _when.Minute, 0);

		set
		{
			if (_syncing
				|| (value.Hours == _when.Hour && value.Minutes == _when.Minute))
			{
				return;
			}

			_when = _when.Date + new TimeSpan(value.Hours, value.Minutes, 0);
			WhenChanged();
		}
	}

	public bool IsBusy
	{
		get;
		private set => SetProperty(ref field, value);
	}

	public bool IsLocating
	{
		get;

		private set
		{
			if (SetProperty(ref field, value))
			{
				LocateCommand.RaiseCanExecuteChanged();
			}
		}
	}

	public string Message
	{
		get;

		private set
		{
			if (SetProperty(ref field, value))
			{
				MessageIsError = false;
			}
		}
	} = string.Empty;

	/// <summary>The message says a load failed (the status block then offers "Try again").</summary>
	public bool MessageIsError
	{
		get;
		private set => SetProperty(ref field, value);
	}

	public string UpdatedText
	{
		get;
		private set => SetProperty(ref field, value);
	} = string.Empty;

	public string? ZoneText
	{
		get;

		private set
		{
			if (SetProperty(ref field, value))
			{
				OnPropertyChanged(nameof(HasZone));
			}
		}
	}

	public bool HasZone =>
		ZoneText is not null;

	public bool HasNearby =>
		Nearby.Count > 0;

	public bool HasQuickPicks =>
		QuickPicks.Count > 0;

	public bool ShowQuickPicks =>
		NoStop && HasQuickPicks;

	public bool ShowHint =>
		NoStop && !HasNearby;

	public bool ShowLines
	{
		get;

		private set
		{
			if (SetProperty(ref field, value))
			{
				OnPropertyChanged(nameof(ShownLines));
			}
		}
	}

	/// <summary>
	/// The line rows the section builds: none while it is folded. The lines load with every stop (the filter chips need
	/// them), and a bound list builds all its rows whether or not they are visible.
	/// </summary>
	public ObservableCollection<StopLineRow>? ShownLines =>
		ShowLines ? Lines : null;

	public bool HasLines =>
		Lines.Count > 0;

	/// <summary>Cancelled rows are hidden by default; when the toggle shows them they are struck through.</summary>
	public bool ShowCancelled
	{
		get;

		private set
		{
			if (SetProperty(ref field, value))
			{
				RebuildRows();
			}
		}
	}

	/// <summary>Whether the chip row has anything to filter: it needs the stop and its lines (and is left out in simple mode).</summary>
	public bool ShowLineFilter =>
		HasStop && LineChips.Count > 0 && SimpleMode.Current.Off;

	private void OnSimpleModeChanged(object? sender, EventArgs e) =>
		OnPropertyChanged(nameof(ShowLineFilter));

	/// <summary>Whether any line is picked (the clear chip appears).</summary>
	public bool HasLineSelection =>
		_selectedLines.Count > 0;

	public bool ShowAccessibility
	{
		get;

		private set => SetProperty(ref field, value);
	}

	/// <summary>What the lines section holds: how many lines serve the stop (once known).</summary>
	public string LinesSummary =>
		Lines.Count == 0
			? string.Empty
			: string.Format(
				CultureInfo.CurrentCulture,
				_localization.CurrentStrings.Extras.LinesCount,
				Lines.Count);

	public string ServicePointsSummary =>
		_servicePointsLoaded && ServicePoints.Count > 0
			? string.Format(
				CultureInfo.CurrentCulture,
				_localization.CurrentStrings.Extras.ServiceCount,
				ServicePoints.Count)
			: _localization.CurrentStrings.Extras.ServiceHint;

	public string AccessibilityMessage
	{
		get;

		private set
		{
			if (SetProperty(ref field, value))
			{
				OnPropertyChanged(nameof(HasAccessibilityMessage));
			}
		}
	} = string.Empty;

	public bool HasAccessibilityMessage =>
		AccessibilityMessage.Length > 0;

	public bool ShowServicePoints
	{
		get;

		private set => SetProperty(ref field, value);
	}

	public string ServicePointsMessage
	{
		get;

		private set
		{
			if (SetProperty(ref field, value))
			{
				OnPropertyChanged(nameof(HasServicePointsMessage));
			}
		}
	} = string.Empty;

	public bool HasServicePointsMessage =>
		ServicePointsMessage.Length > 0;

	/// <summary>Where this line actually goes: the next run of the line from this stop's board, both
	/// directions when they can be told apart, as one map.</summary>
	private async Task OpenLineMapAsync(StopLineRow row)
	{
		if (Stop is not { } stop)
		{
			return;
		}

		try
		{
			var station =
				new Station
				{
					Id = stop.Id ?? string.Empty,
					ProviderId = stop.ProviderId,
					Name = stop.Name,
					Place = stop.Place,
					Latitude = stop.Latitude,
					Longitude = stop.Longitude
				};

			IReadOnlyList<LineCourse> courses =
				await _lineCourses.BothDirectionsAsync(
					new TransitLine { Name = row.Line.Name, Mode = row.Line.Mode },
					station,
					_settings.TimeoutSeconds);

			if (courses.Count == 0)
			{
				Message = _localization.CurrentStrings.Extras.LineMapNone;

				return;
			}

			LineCourse first = courses[0];

			string title =
				string.Format(
					CultureInfo.CurrentCulture,
					_localization.CurrentStrings.Extras.LineCourseTitle,
					first.LineName,
					first.FirstTerminus ?? string.Empty,
					first.LastTerminus ?? string.Empty);

			// B4: the diversions note of the line rides along (active route changes; failures stay quiet).
			string? notice = await LineCourseNotices.OfLineAsync(_network, first.LineName);

			await MapScenes.OpenAsync(
				MapScenes.FromLineCourses(courses),
				title,
				notice: notice);
		}
		catch (Exception ex)
		{
			DiagnosticLog.Write($"[Departures] line map for {row.Line.Name} failed: {ex.Message}");
		}
	}

	/// <summary>
	/// Stop ids, lines and boards belong to one provider: after a switch nothing of the old one is kept, and the
	/// quick picks are those of the new provider's favourites and recents.
	/// </summary>
	private void OnProviderChanged(object? sender, string providerId) =>
		MainThread.BeginInvokeOnMainThread(
			() =>
			{
				if (IsDisposed)
				{
					return;
				}

				_refresh?.Cancel();
				_info?.Cancel();
				_previews?.Cancel();

				Stop = null;
				_current = [];
				Rows.Clear();
				Nearby.Clear();
				Lines.Clear();
				LineChips.Clear();
				_selectedLines.Clear();
				ShowCancelled = false;
				_linesLoaded = false;
				Accessibility.Clear();
				AccessibilityMessage = string.Empty;
				_accessibilityFor = null;
				ServicePoints.Clear();
				ServicePointsMessage = string.Empty;
				_servicePointsLoaded = false;
				ZoneText = null;
				Message = string.Empty;

				OnPropertyChanged(nameof(HasLines));
				OnPropertyChanged(nameof(LinesSummary));
				OnPropertyChanged(nameof(ServicePointsSummary));
				OnPropertyChanged(nameof(HasLineSelection));
				OnPropertyChanged(nameof(ShowLineFilter));

				RefreshQuickPicks();
			});

	/// <summary>Called by the page after a place search for this page.</summary>
	public void SetStop(Location stop)
	{
		ArgumentNullException.ThrowIfNull(stop);

		if (!stop.IsStation)
		{
			return;
		}

		try
		{
			_store.AddRecent(stop);
		}
		catch (Exception ex)
		{
			DiagnosticLog.Write($"Remembering the place failed: {ex.Message}");
		}

		Stop = stop;
		_current = [];
		Rows.Clear();
		Lines.Clear();
		_linesLoaded = false;
		_selectedLines.Clear();
		ShowCancelled = false;
		LineChips.Clear();
		OnPropertyChanged(nameof(HasLineSelection));
		OnPropertyChanged(nameof(ShowLineFilter));
		Accessibility.Clear();
		AccessibilityMessage = string.Empty;
		_accessibilityFor = null;
		ServicePoints.Clear();
		ServicePointsMessage = string.Empty;
		_servicePointsLoaded = false;
		ZoneText = null;
		Message = string.Empty;
		OnPropertyChanged(nameof(HasLines));
		OnPropertyChanged(nameof(LinesSummary));
		OnPropertyChanged(nameof(ServicePointsSummary));

		_ = RefreshAsync();
		_ = LoadStopInfoAsync(stop);

		// Sections the passenger left open follow the new stop.
		if (ShowAccessibility)
		{
			_ = LoadAccessibilityAsync(stop);
		}

		if (ShowServicePoints)
		{
			_ = LoadServicePointsAsync();
		}
	}

	/// <summary>When the board was last asked for.</summary>
	private long _refreshAt;

	/// <summary>Reloads the departures. <paramref name="silent"/>: no busy indicator, and an error keeps what is shown.</summary>
	public async Task RefreshAsync(bool silent = false)
	{
		if (Stop is not { } stop || IsDisposed)
		{
			// A pull set the refresh control's own state; told again, it follows ours back (no stop: not busy).
			OnPropertyChanged(nameof(IsBusy));

			return;
		}

		// A quiet pass while the board is being fetched anyway would only cancel that fetch and ask again (opening
		// a stop did exactly that: the page's appearance followed the stop's own load, and the kept-board preview
		// of the first request was dropped with it).
		if (silent && (IsBusy || Environment.TickCount64 - _refreshAt < 3000))
		{
			return;
		}

		_refreshAt = Environment.TickCount64;

		_refresh?.Cancel();

		var cts = new CancellationTokenSource();
		_refresh = cts;

		if (!silent)
		{
			IsBusy = true;
		}

		// An empty board waits for the network: the stop's kept board stands in meanwhile, stamped.
		if (!silent && IsNow && Rows.Count == 0 && stop.Id is { } previewId)
		{
			_ = PreviewKeptBoardAsync(previewId, cts);
		}

		try
		{
			if (IsNow)
			{
				SetWhen(Format.NowLocal());
			}

			DepartureBoard board =
				await _departures.GetDeparturesAsync(
					new DepartureQuery
					{
						Stop = stop,
						Time = IsNow ? null : Format.ToOffset(_when),
						IsArrival = IsArrival,
						Limit = 25,
						TimeoutSeconds = _settings.TimeoutSeconds
					},
					cts.Token);

			if (cts.IsCancellationRequested || IsDisposed)
			{
				return;
			}

			_current = board.Departures;
			RebuildRows();
			RebuildLineChips();

			// The board of now is what the page can still answer offline (B7); a board for a chosen
			// other time is not. The widget board passes write the same cache from their own side.
			if (IsNow)
			{
				BoardCache.Store(_providers.SelectedId, stop, IsArrival, _current);
			}

			// What is shown, not what was fetched: a filter that empties the board is honest about it.
			Message =
				Rows.Count == 0
					? _localization.CurrentStrings.Departures.NoDepartures
					: string.Empty;

			UpdatedText =
				string.Format(
					CultureInfo.CurrentCulture,
					_localization.CurrentStrings.Departures.Updated,
					Format.Time(Format.Now()));
		}
		catch (OperationCanceledException)
		{
		}
		catch (Exception ex)
		{
			DiagnosticLog.Write($"Departures failed: {ex}");

			// A request that another one has replaced (another stop, another time) has nothing to say
			// anymore, whatever it failed with: its error or its stop's kept board would land on the new one.
			if (cts.IsCancellationRequested || IsDisposed)
			{
				return;
			}

			// Offline, or the provider is down: the last board of this stop still answers, stamped with
			// when it was fetched (B7). Only when nothing is on screen — a silent pass keeps the rows it
			// has, and those are at least as fresh as the cache. A cache miss is today's error path.
			if (IsNow
				&& (Rows.Count == 0 || ReferenceEquals(_previewFor, cts))
				&& stop.Id is { } stopId
				&& BoardCache.Find(_providers.SelectedId, stopId, IsArrival) is { } cached)
			{
				_current = cached.Departures;
				RebuildRows();
				RebuildLineChips();

				Message =
					string.Format(
						CultureInfo.CurrentCulture,
						_localization.CurrentStrings.Departures.CachedBoard,
						Format.Time(cached.Fetched));

				UpdatedText = string.Empty;
			}
			else if (!silent || Rows.Count == 0)
			{
				Message =
					UserError.Text(ex, _settings.ShowTechnicalDetails);
				MessageIsError = true;
			}
			else
			{
				// A quiet pass that failed keeps its rows, and they keep counting down.
				foreach (DepartureRow row in Rows)
				{
					row.Tick();
				}
			}
		}
		finally
		{
			if (ReferenceEquals(_refresh, cts))
			{
				IsBusy = false;
			}
		}

		if (ReferenceEquals(_previewFor, cts))
		{
			_previewFor = null;
		}

		// A refresh the passenger asked for also freshens the nearby previews; the 30-second pass does not.
		if (!silent && Nearby.Count > 0 && !IsDisposed && Environment.TickCount64 - _previewsAt > 20_000)
		{
			_ = LoadNearbyPreviewsAsync();
		}
	}

	/// <summary>
	/// Shows the stop's kept board (B7) while <paramref name="fetch"/> is still under way, without its departed rows.
	/// Read off the UI thread; dropped when the answer, another request or a row came first.
	/// </summary>
	private async Task PreviewKeptBoardAsync(string stopId, CancellationTokenSource fetch)
	{
		string providerId = _providers.SelectedId;
		bool isArrival = IsArrival;
		CachedBoard? kept;

		try
		{
			kept = await Task.Run(() => BoardCache.Find(providerId, stopId, isArrival));
		}
		catch (Exception ex)
		{
			DiagnosticLog.Write($"Reading the kept board failed: {ex.Message}");

			return;
		}

		if (kept is null
			|| IsDisposed
			|| fetch.IsCancellationRequested
			|| !ReferenceEquals(_refresh, fetch)
			|| !IsBusy
			|| Rows.Count > 0)
		{
			return;
		}

		DateTimeOffset gone = DateTimeOffset.UtcNow.AddMinutes(-1);
		List<Departure> upcoming = [.. kept.Departures.Where(departure => departure.Effective >= gone)];

		if (upcoming.Count == 0)
		{
			return;
		}

		_previewFor = fetch;
		_current = upcoming;
		RebuildRows();
		RebuildLineChips();

		// The stamp goes into the "updated" line under the board: a message above the board would push it down
		// when it comes and up when it goes (nothing may move vertically while the page settles).
		UpdatedText =
			string.Format(
				CultureInfo.CurrentCulture,
				_localization.CurrentStrings.Departures.CachedBoardUpdating,
				Format.Time(kept.Fetched));
	}

	/// <summary>Stops near the device; the nearest becomes the stop when none is chosen yet.</summary>
	private async Task LocateAsync()
	{
		if (IsLocating)
		{
			return;
		}

		IsLocating = true;

		// The stops found belong to the provider that was selected when the search began: an answer that
		// arrives after a switch would put the old provider's stops into the list the switch just cleared.
		string provider = _providers.SelectedId;

		try
		{
			(double Latitude, double Longitude)? position =
				await _locator.LocateAsync();

			if (IsDisposed || provider != _providers.SelectedId)
			{
				return;
			}

			if (position is not { } here)
			{
				Message =
					_locator.Failure == DeviceLocationFailure.PermissionDenied
						? _localization.CurrentStrings.Plan.LocationPermissionDenied
						: _localization.CurrentStrings.Plan.LocationUnavailable;

				return;
			}

			_here = here;

			IReadOnlyList<NearbyStop> found =
				await _network.GetNearbyStopsAsync(
					here.Latitude,
					here.Longitude,
					NearbyRadius);

			if (found.Count == 0)
			{
				// The map has no pins for it: the stop search around the position still names the nearest.
				IReadOnlyList<Location> stops =
					await _locations.SearchByCoordinatesAsync(
						here.Latitude,
						here.Longitude,
						timeout: TimeSpan.FromSeconds(_settings.TimeoutSeconds));

				found =
					(List<NearbyStop>)
					[.. stops
						.Take(10)
						.Select(
							stop =>
								new NearbyStop
								{
									Stop = stop,
									DistanceMeters =
										stop.Latitude is { } latitude && stop.Longitude is { } longitude
											? (int)Math.Round(
												GeoMath.DistanceMeters(here.Latitude, here.Longitude, latitude, longitude))
											: 0
								})];
			}

			if (IsDisposed || provider != _providers.SelectedId)
			{
				return;
			}

			Nearby.Clear();

			// Nearest first (the same order the "next departures around" widget uses): the preview cap
			// then reaches the stops that matter.
			foreach (NearbyStop stop in found.OrderBy(stop => stop.DistanceMeters))
			{
				Nearby.Add(new NearbyRow(stop) { Owner = this });
			}

			OnPropertyChanged(nameof(HasNearby));
			OnPropertyChanged(nameof(ShowHint));

			if (found.Count == 0)
			{
				Message = _localization.CurrentStrings.Plan.NoStopNearby;
			}
			else
			{
				// The nearest rows preview their next departures (the widget's shared path, one row at a time).
				// A stop set here loads its board first and the previews follow that (one pass, not two).
				_previewsAt = 0;

				if (Stop is null)
				{
					SetStop(found[0].Stop);
				}
				else
				{
					_ = LoadNearbyPreviewsAsync();
				}
			}
		}
		catch (OperationCanceledException)
		{
		}
		catch (Exception ex)
		{
			DiagnosticLog.Write($"Locating failed: {ex}");

			Message =
				UserError.Text(ex, _settings.ShowTechnicalDetails);
		}
		finally
		{
			IsLocating = false;
		}
	}

	/// <summary>Arrivals instead of departures and/or a time other than now, before a stop is set (which then loads).</summary>
	public void ApplyBoard(bool arrivals, DateTime? when)
	{
		IsArrival = arrivals;

		if (when is { } time)
		{
			IsNow = false;
			SetWhen(time);
		}
	}

	private void SetMode(bool arrival)
	{
		if (IsArrival == arrival)
		{
			return;
		}

		IsArrival = arrival;
		_ = RefreshAsync();
	}

	private void SetNow()
	{
		IsNow = true;
		SetWhen(Format.NowLocal());
		_ = RefreshAsync();
	}

	private void WhenChanged()
	{
		IsNow = false;
		OnPropertyChanged(nameof(Date));
		OnPropertyChanged(nameof(Time));
		_ = RefreshAsync();
	}

	private void SetWhen(DateTime value)
	{
		_syncing = true;

		try
		{
			_when = value;
			OnPropertyChanged(nameof(Date));
			OnPropertyChanged(nameof(Time));
		}
		finally
		{
			_syncing = false;
		}
	}

	private void RebuildRows()
	{
		// The board is refreshed every half minute and hardly changes: rows that show the same stay as they are.
		List<DepartureRow> board =
			[.. BoardFilter.Apply(_current, _selectedLines, ShowCancelled)
				.Select(departure => new DepartureRow(departure) { Owner = this })];

		CollectionSync.Merge(
			Rows,
			board,
			static (shown, next) => shown.Shows(next));

		// The rows that stayed count down in place.
		foreach (DepartureRow row in Rows)
		{
			row.Tick();
		}
	}

	/// <summary>Favourites first, then recently used stops (stops only: places without a stop id have no departures).</summary>
	public void RefreshQuickPicks()
	{
		HashSet<string> seen = [with(StringComparer.OrdinalIgnoreCase)];
		List<Location> picks = [];

		foreach (Location place in _store.Favourites.Concat(_store.Recents))
		{
			if (place.IsStation
				&& place.StopKey is { } key
				&& seen.Add(key))
			{
				picks.Add(place);
			}

			if (picks.Count >= 8)
			{
				break;
			}
		}

		// Called on every appearance: the same picks keep their chips.
		if (picks.Select(place => place.StopKey).SequenceEqual(QuickPicks.Select(place => place.StopKey)))
		{
			return;
		}

		QuickPicks.Clear();

		foreach (Location place in picks)
		{
			QuickPicks.Add(place);
		}

		OnPropertyChanged(nameof(HasQuickPicks));
		OnPropertyChanged(nameof(ShowQuickPicks));
	}

	private void OnLocalizationChanged(
		object? sender,
		System.ComponentModel.PropertyChangedEventArgs e) =>
		MainThread.BeginInvokeOnMainThread(
			() =>
			{
				if (IsDisposed)
				{
					return;
				}

				OnPropertyChanged(nameof(StopName));
				OnPropertyChanged(nameof(LinesSummary));
				OnPropertyChanged(nameof(ServicePointsSummary));

				// Kept rows hold words and colours of when they were built: rebuild them all.
				Rows.Clear();
				RebuildRows();
			});

	private void OnModeColorSetChanged(object? sender, EventArgs e) =>
		OnLocalizationChanged(sender, new System.ComponentModel.PropertyChangedEventArgs(null));

	protected override void OnDisposing()
	{
		_refresh?.Cancel();
		_info?.Cancel();
		_previews?.Cancel();
	}
}
