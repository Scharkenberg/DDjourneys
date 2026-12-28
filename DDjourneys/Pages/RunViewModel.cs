using DDjourneys.Core.Diagnostics;
using DDjourneys.Core.Providers;
using DDjourneys.Controls;
using System.Collections.ObjectModel;
using System.Globalization;
using DDjourneys.Core.Models;
using DDjourneys.Core.Tracking;
using DDjourneys.Core.Services;
using DDjourneys.Localization;
using DDjourneys.Support;

namespace DDjourneys.Pages;

/// <summary>One stop of the vehicle's run.</summary>
public sealed record RunRow(RunStop Stop, bool IsPassed = false, bool IsCurrent = false, bool ShowPlace = true, bool HasNotes = false)
{
	/// <summary>Without its city: a row that leaves the city out has nothing left to take it off by.</summary>
	public string Name => StopLabel.NameFor(Stop.Station.Name, Stop.Station.Place);

	/// <summary>The stop's city, only where it differs from the stop before (the first stop always says it).</summary>
	public string? Place => ShowPlace ? PlaceOf(Stop) : null;

	public static string? PlaceOf(RunStop stop) => StopLabel.PlaceFor(stop.Station.Name, stop.Station.Place);

	public string TimeText => Stop.Effective is { } time ? Format.Time(time) : string.Empty;

	public string? DelayText => Stop.IsCancelled ? null : Format.Delay(Stop.Delay);

	public bool IsEarly => Format.IsOnTime(Stop.Delay);

	public double TimesWidth => HasNotes ? Format.TimeWidth : 0;

	public bool IsCancelled => Stop.IsCancelled;

	/// <summary>The line under the name: the stop is left out, or the vehicle is here.</summary>
	public string? StatusText =>
		IsCancelled ? LocalizationService.Current.CurrentStrings.Departures.Cancelled
		: IsCurrent ? LocalizationService.Current.CurrentStrings.Departures.VehicleHere : null;

	public bool HasStatus => IsCancelled || IsCurrent;

	public OccupancyLevel Occupancy => Stop.Occupancy;

	public double RowOpacity => IsPassed ? 0.55 : 1;

	public string Description =>
		$"{Name}, {TimeText}" + (DelayText is { } delay ? $", {delay}" : string.Empty)
		+ (StatusText is { } status ? $", {status}" : string.Empty);
}

/// <summary>The stops a departing vehicle serves (dm/trip), with the position of the vehicle.</summary>
public sealed partial class RunViewModel : StatusViewModel, IQueryAttributable
{
	private readonly DepartureService _departures;
	private readonly AppSettings _settings;
	private readonly LocalizationService _localization;
	private readonly ProviderRegistry _providers;
	private readonly NetworkService _network;
	private readonly IJourneyTracker _tracker;
	private Departure? _departure;

	// The provider that answered the departure (frozen with it: the star writes the watch of that provider).
	private string _providerId = string.Empty;
	private GeoPosition? _vehicle;

	// The whole answer the run came in: the vehicle's itinerary around the run, and the real line
	// of the route when the provider has it. Kept with the rows so the live page and the map show them.
	private IReadOnlyList<RunStop> _window = [];
	private IReadOnlyList<(double Latitude, double Longitude)> _routePath = [];
	private CancellationTokenSource? _load;

	public RunViewModel(DepartureService departures, AppSettings settings, ProviderRegistry providers,
		NetworkService network, IJourneyTracker tracker)
	{
		_departures = departures;
		_settings = settings;
		_providers = providers;
		_network = network;
		_tracker = tracker;
		_localization = LocalizationService.Current;

		// A plain command, not an AsyncCommand: the RefreshView must stay usable the whole time (an AsyncCommand
		// reports "cannot execute" while it runs and the control disables itself with it).
		// The refresh control runs its command also when the page's own load switches it on: that load is no pull
		// (every opened stop, run and disruption list was asked for twice).
		RefreshCommand =
			new Command(() =>
			{
				if (!_loading) _ = LoadAsync();
			});

		OpenMapCommand = new AsyncCommand(OpenMapAsync);

		OpenLineMapCommand = new AsyncCommand(OpenLineMapAsync);

		ToggleWatchCommand = new Command(ToggleWatch);
	}

	/// <summary>Pull to refresh.</summary>
	public Command RefreshCommand { get; }

	/// <summary>
	/// The one map button: the live map (the stops, the course and where the vehicle is) when the line can be
	/// followed, else the stops of the run with the position the times imply.
	/// </summary>
	public AsyncCommand OpenMapCommand { get; }

	/// <summary>Shows the course of the whole line (the window already loaded, no extra request).</summary>
	public AsyncCommand OpenLineMapCommand { get; }

	/// <summary>Watches or forgets the run's line for disruptions (the star, filled when watched).</summary>
	public Command ToggleWatchCommand { get; }

	/// <summary>At least two stops of the run have a position.</summary>
	public bool CanShowMap =>
		Rows.Count(row => row.Stop.Station.Latitude is not null && row.Stop.Station.Longitude is not null) >= 2;

	/// <summary>The whole line can be drawn: the run's window carries a geometry or positioned stops.</summary>
	public bool CanShowLineMap =>
		_routePath is { Count: > 1 }
		|| _window.Count(stop => stop.Station.Latitude is not null && stop.Station.Longitude is not null) >= 2;

	/// <summary>The line is a plain number, so its vehicles can be looked up on the live page.</summary>
	public bool CanShowLive =>
		int.TryParse(Title.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out _);

	public ObservableCollection<RunRow> Rows { get; } = [];

	public string Title
	{
		get;
		private set => SetProperty(ref field, value, [nameof(CanShowLive), nameof(WatchDescription)]);
	} = string.Empty;

	public string? Direction { get; private set => SetProperty(ref field, value, [nameof(HasDirection)]); }

	public bool HasDirection => !string.IsNullOrWhiteSpace(Direction);

	public ChipLook? Look { get; private set => SetProperty(ref field, value); }

	/// <summary>Whether the passenger watches the run's line for disruptions (provider-scoped).</summary>
	public bool IsWatched
	{
		get;
		private set => SetProperty(ref field, value, [nameof(WatchStar), nameof(WatchDescription)]);
	}

	public IconGlyph WatchStar => IsWatched ? IconGlyph.StarFilled : IconGlyph.Star;

	/// <summary>"Watch line 11" / "Stop watching line 11": what the star says to a screen reader.</summary>
	public string WatchDescription =>
		string.Format(
			CultureInfo.CurrentCulture,
			IsWatched
				? _localization.CurrentStrings.WatchedLines.UnwatchLine
				: _localization.CurrentStrings.WatchedLines.WatchLine,
			Title);

	/// <summary>True while the run loads; the RefreshView shows its spinner with it (one way).</summary>
	public bool IsBusy
	{
		get;
		private set
		{
			field = value;

			// Always notify: the control may have set its own state on a pull, and it must follow ours back.
			OnPropertyChanged();
		}
	}

	/// <summary>"Runs Mon–Fri" when the provider names the operating days of this run.</summary>
	public string? OperatingText
	{
		get;
		private set => SetProperty(ref field, value, [nameof(HasOperatingText)]);
	}

	public bool HasOperatingText => !string.IsNullOrWhiteSpace(OperatingText);

	/// <summary>
	/// "Stay in the vehicle - this line also reaches the destination". Shown when the passenger is riding
	/// this very run as part of a followed journey, the plan says to transfer at the end of this ride, and the
	/// run's own stop list serves the journey's destination after that.
	/// </summary>
	public string? StayText { get; private set => SetProperty(ref field, value, [nameof(HasStayText)]); }

	public bool HasStayText => !string.IsNullOrWhiteSpace(StayText);

	public void ApplyQueryAttributes(IDictionary<string, object> query)
	{
		if (query.TryGetValue(Routes.DepartureData, out object? value) && value is Departure departure)
		{
			_departure = departure;

			// The provider of the board this departure came from owns the watch of its line.
			_providerId = _providers.SelectedId;

			Title =
				string.IsNullOrWhiteSpace(departure.Line.Name)
					? Format.TransportMode(departure.Line.Mode)
					: departure.Line.Name;

			Direction = departure.Line.Destination;
			Look = ModeChips.For(departure.Line.Mode);
			IsWatched = WatchedLines.IsWatched(_providerId, departure.Line.Name);

			_ = LoadAsync();
		}
	}

	/// <summary>The star in the header: watches or forgets the run's line (the provider of this run owns it).</summary>
	private void ToggleWatch()
	{
		if (_providerId.Length == 0 || string.IsNullOrWhiteSpace(Title)) return;

		try
		{
			IsWatched = WatchedLines.Toggle(_providerId, Title);
		}
		catch (Exception ex) { DiagnosticLog.Write($"Watching the line {Title} failed: {ex.Message}"); }
	}

	private async Task OpenMapAsync()
	{
		if (_departure is not { } departure) return;

		// A position the provider reported beats the live lookup by line number; the static map shows it.
		if (CanShowLive && _vehicle is null)
		{
			await ShowLiveAsync();

			return;
		}

		try
		{
			bool shown =
				await MapScenes.OpenAsync(
					MapScenes.FromRun((List<RunStop>)[.. Rows.Select(row => row.Stop)], departure.Line.Mode,
						Rows.ToList().FindIndex(row => row.IsCurrent), _vehicle, Title, _routePath),
					Title,
					this);

			if (!shown)
			{
				Message = _localization.CurrentStrings.Extras.MapNoData;
			}
		}
		catch (Exception ex) { DiagnosticLog.Write($"Opening the map failed: {ex.Message}"); }
	}

	/// <summary>The whole line: the run's window, already loaded, drawn as the line's course.</summary>
	private async Task OpenLineMapAsync()
	{
		if (_departure is not { } departure) return;

		LineCourse? course = LineCourseService.FromDetail(departure,
			new RunDetail(_window) { Vehicle = _vehicle, Path = _routePath });

		if (course is null) return;

		await LineCourseNotices.OpenAsync(_network, (List<LineCourse>)[course], this);
	}

	private async Task ShowLiveAsync()
	{
		if (!CanShowLive) return;

		try
		{
			var parameters = new ShellNavigationQueryParameters { [Routes.Line] = Title.Trim() };

			// This run, not the whole line: the live page picks its vehicle out of the line's by the course.
			// It shows the vehicle's whole itinerary with it — the stops outside the run quiet grey — and
			// the real line of the route when the provider has it.
			List<RunStop> window =
				[.. _window
					.Where(
						stop => stop.Station.Latitude is { } lat
							&& stop.Station.Longitude is { } lon
							&& !(lat == 0 && lon == 0))];

			(int Start, int End)? ride = RunCourse.Locate(window, _departure?.Scheduled);

			TrackTarget target =
				new()
				{
					Line = Title.Trim(),
					Mode = _departure?.Line.Mode ?? TransitMode.Unknown,
					Direction = Direction,
					Course =
						(List<CoursePoint>)
						[.. Rows
							.Where(row => row.Stop.Station.Latitude is not null && row.Stop.Station.Longitude is not null)
							.Select(
								row => new CoursePoint(row.Stop.Station.Latitude!.Value,
									row.Stop.Station.Longitude!.Value, row.Stop.Effective, row.Stop.Station.Name,
									row.Stop.Station.Id))],
					Itinerary =
						(List<CoursePoint>)
						[.. window
							.Select(
								stop => new CoursePoint(stop.Station.Latitude!.Value,
									stop.Station.Longitude!.Value, stop.Effective, stop.Station.Name,
									stop.Station.Id))],
					RideStart = ride?.Start ?? -1,
					RideEnd = ride?.End ?? -1,
					Path = _routePath is { Count: > 1 } ? _routePath : null
				};

			if (target.IsUsable)
			{
				parameters[Routes.Track] = target;
			}

			// Beside this page as a pane in a wide window (see Panes).
			await Panes.GoToAsync(Routes.Vehicles, parameters, this);
		}
		catch (Exception ex) { DiagnosticLog.Write($"Opening the live page failed: {ex.Message}"); }
	}

	/// <summary>
	/// Looks for the followed journey whose current ride is this run (same line, and the run serves the
	/// boarding stop at the ride's own time) and asks <see cref="StayInVehicle"/> whether the run also serves
	/// the journey's destination after the stop the plan transfers at. Nothing is guessed: no match, no hint.
	/// </summary>
	private void UpdateStayHint()
	{
		StayText = null;

		if (_departure is not { } departure
			|| Rows.Count == 0
			|| string.IsNullOrWhiteSpace(departure.Line.Name))
		{
			return;
		}

		foreach (WatchedJourney journey in _tracker.Watched)
		{
			if (journey.Status != WatchStatus.Active
				|| journey.Phase != TrackingPhase.InProgress
				|| string.IsNullOrWhiteSpace(journey.CurrentLine)
				|| !SameLine(departure.Line.Name, journey.CurrentLine))
			{
				continue;
			}

			if (_tracker.GetTrip(journey.PlanId) is not { } trip) continue;

			TrackedSegment? ride =
				trip.Segments.FirstOrDefault(segment => segment.IsCurrent && !segment.IsWalk);

			if (ride is null || ride.Stops.Count == 0 || ride.Stops[0].Effective is not { } boarded) continue;

			// This run must really be the ride under way: it serves the boarding stop at the ride's own time.
			if (!Rows.Any(
					row =>
						row.Stop.Effective is { } at
						&& Math.Abs((at - boarded).TotalSeconds) <= 90
						&& string.Equals(row.Stop.Station.Name, ride.Stops[0].Name,
							StringComparison.OrdinalIgnoreCase)))
			{
				continue;
			}

			List<CourseStop> run =
				[.. Rows.Select(
					row => new CourseStop(row.Stop.Station.Id, row.Stop.Station.Name, row.Stop.Effective))];

			if (StayInVehicle.After(
					run,
					transferId: null,
					transferName: ride.Stops[^1].Name,
					destinationId: null,
					destinationName: journey.Destination ?? string.Empty)
					is not { } hint)
			{
				continue;
			}

			TrackingStrings strings = _localization.CurrentStrings.Tracking;

			StayText =
				hint.At is { } reaches
					? string.Format(CultureInfo.CurrentCulture, strings.StayInVehicleAt, journey.Destination,
						Format.Time(reaches))
					: string.Format(CultureInfo.CurrentCulture, strings.StayInVehicle, journey.Destination);

			return;
		}
	}

	/// <summary>Line names with or without spaces are the same line (the boards' rule).</summary>
	private static bool SameLine(string? one, string? two)
	{
		if (one is null || two is null) return false;

		return string.Equals(one.Replace(" ", string.Empty, StringComparison.Ordinal).Trim(),
			two.Replace(" ", string.Empty, StringComparison.Ordinal).Trim(),
			StringComparison.OrdinalIgnoreCase);
	}

	/// <summary>A load is under way (set before <see cref="IsBusy"/>).</summary>
	private bool _loading;

	private async Task LoadAsync()
	{
		if (_departure is not { } departure || IsDisposed) return;

		_load?.Cancel();

		var cts = new CancellationTokenSource();
		_load = cts;
		_loading = true;
		IsBusy = true;

		try
		{
			RunDetail detail =
				await _departures.GetRunDetailAsync(departure, _settings.TimeoutSeconds, cts.Token);

			if (cts.IsCancellationRequested || IsDisposed) return;

			if (Show(detail, departure))
			{
				Kept[KeyOf(departure)] = (DateTimeOffset.Now, detail);
				Message = string.Empty;
			}
		}
		catch (OperationCanceledException) { }
		catch (Exception ex)
		{
			DiagnosticLog.Write($"Run failed: {ex}");

			// The rows from the last good load stay; only the note changes. A page opened offline shows the course this
			// session last had for the run, stamped with its time.
			if (Rows.Count == 0 && Kept.TryGetValue(KeyOf(departure), out (DateTimeOffset At, RunDetail Detail) kept)
				&& Show(kept.Detail, departure))
			{
				Message = string.Format(System.Globalization.CultureInfo.CurrentCulture,
					_localization.CurrentStrings.Departures.CachedBoard, Format.Time(kept.At));
			}
			else
			{
				ShowFailure(UserError.Text(ex, _settings.ShowTechnicalDetails));
			}
		}
		finally
		{
			if (ReferenceEquals(_load, cts))
			{
				_loading = false;
				IsBusy = false;
			}
		}
	}

	// The last course per run, for the session: what the page shows when it cannot ask.
	private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (DateTimeOffset At, RunDetail Detail)> Kept =
		new(StringComparer.Ordinal);

	private static string KeyOf(Departure departure) => $"{departure.StopId}|{departure.Id}|{departure.Scheduled:O}";

	/// <summary>Shows the run; false (and a note) when the answer holds no course of it.</summary>
	private bool Show(RunDetail detail, Departure departure)
	{
		IReadOnlyList<RunStop> stops = detail.Stops;

		// One journey, and the vehicle where its times say it is (not at the stop the search started from).
		IReadOnlyList<RunStop> course = RunCourse.Isolate(stops, departure.Scheduled);

		// An empty answer never wipes what is on screen: stale rows with a note beat a blank page, and the
		// list, the vehicle marker and the map stay in step with each other.
		if (course.Count == 0)
		{
			Message =
				departure.Effective < DateTimeOffset.UtcNow
					? _localization.CurrentStrings.Extras.RunDeparted
					: _localization.CurrentStrings.Departures.NoRun;

			return false;
		}

		int here = RunCourse.VehicleIndex(course, DateTimeOffset.UtcNow);

		bool notes = course.Any(stop => !stop.IsCancelled && Format.Delay(stop.Delay) is not null);

		List<RunRow> rows = [with(capacity: course.Count)];

		for (int i = 0; i < course.Count; i++)
		{
			bool newPlace = i == 0 || !string.Equals(RunRow.PlaceOf(course[i]), RunRow.PlaceOf(course[i - 1]),
				StringComparison.Ordinal);
			rows.Add(new RunRow(course[i], i < here, i == here, newPlace, notes));
		}

		CollectionSync.Show(Rows, rows);

		_vehicle = detail.Vehicle;
		_window = detail.Stops;
		_routePath = detail.Path;

		OperatingText =
			OperatingDaysText.Describe(detail.OperatingDays, _localization.CurrentStrings.Extras);

		UpdateStayHint();

		Notify(nameof(CanShowMap), nameof(CanShowLineMap));

		return true;
	}

	protected override void OnDisposing() => _load?.Cancel();
}
