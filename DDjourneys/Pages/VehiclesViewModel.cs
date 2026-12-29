using DDjourneys.Controls;
using DDjourneys.Core.Diagnostics;
using System.Collections.ObjectModel;
using System.Globalization;
using DDjourneys.Core.Mapping;
using DDjourneys.Core.Tracking.Live;
using DDjourneys.Core.Models;
using DDjourneys.Core.Providers;
using DDjourneys.Core.Services;
using DDjourneys.Localization;
using DDjourneys.Support;

namespace DDjourneys.Pages;

/// <summary>One vehicle on the live list; updated in place as new positions arrive.</summary>
public sealed partial class VehicleRow : ObservableObject
{
	/// <summary>The page view model whose commands the row's buttons run (bound directly: no ancestor lookup per row).</summary>
	public VehiclesViewModel? Owner { get; init; }

	public VehicleRow(LiveVehicle vehicle)
	{
		Vehicle = vehicle;
		Key = vehicle.Key;
	}

	public string Key { get; }

	public LiveVehicle Vehicle { get; private set; }

	public string LineText => string.Format(CultureInfo.CurrentCulture,
		LocalizationService.Current.CurrentStrings.Extras.LiveLine, Vehicle.Name);

	/// <summary>Where it goes, else the ride's number.</summary>
	public string RunText => Vehicle.Direction is { Length: > 0 } direction ? $"→ {direction}" : string.Format(CultureInfo.CurrentCulture,
		LocalizationService.Current.CurrentStrings.Extras.LiveRun, Vehicle.Run);

	public string DelayText => MapScenes.DelayText(Vehicle.Delay);

	public bool HasDelay => Vehicle.Delay is not null;

	public string SourceText
	{
		get
		{
			ExtrasStrings strings = LocalizationService.Current.CurrentStrings.Extras;

			return Vehicle.Source switch
			{
				VehicleSource.Gps => strings.LiveSourceGps,
				VehicleSource.Telegram => strings.LiveSourceTelegram,
				VehicleSource.Estimated => Vehicle.NextStop is { Length: > 0 } stop
					? $"{strings.LiveSourceEstimated} · {string.Format(CultureInfo.CurrentCulture, LocalizationService.Current.CurrentStrings.Tracking.NextStop, stop)}"
					: strings.LiveSourceEstimated,
				_ => string.Empty
			};
		}
	}

	public string AgeText
	{
		get
		{
			// An estimate is of now.
			if (Vehicle.IsEstimated) return string.Empty;

			ExtrasStrings strings = LocalizationService.Current.CurrentStrings.Extras;

			double seconds = Math.Max(0, (DateTimeOffset.UtcNow - Vehicle.Time).TotalSeconds);

			return seconds < 90
				? string.Format(CultureInfo.CurrentCulture, strings.LiveSecondsAgo, (int)seconds)
				: string.Format(CultureInfo.CurrentCulture, strings.LiveMinutesAgo, (int)(seconds / 60));
		}
	}

	public string Description => string.Join(", ", new[] { LineText, RunText, SourceText, DelayText, AgeText }.Where(text => text.Length > 0));

	public void Update(LiveVehicle vehicle)
	{
		if (vehicle.Time < Vehicle.Time) return;

		Vehicle = vehicle;
		Refresh();
	}

	/// <summary>Re-reads every text (a new position, or just time passing).</summary>
	public void Refresh()
	{
		// Only what reads differently is told to the view: this runs for every row every two seconds, and five
		// notifications a row meant five bindings read and five texts set again whether or not anything changed.
		(string? Delay, bool HasDelay, string? Source, string? Age) now = (DelayText, HasDelay, SourceText, AgeText);

		if (now == _shown) return;

		(string? Delay, bool HasDelay, string? Source, string? Age) before = _shown;

		_shown = now;

		if (now.Delay != before.Delay)
		{
			OnPropertyChanged(nameof(DelayText));
		}

		if (now.HasDelay != before.HasDelay)
		{
			OnPropertyChanged(nameof(HasDelay));
		}

		if (now.Source != before.Source)
		{
			OnPropertyChanged(nameof(SourceText));
		}

		if (now.Age != before.Age)
		{
			OnPropertyChanged(nameof(AgeText));
		}

		OnPropertyChanged(nameof(Description));
	}

	private (string? Delay, bool HasDelay, string? Source, string? Age) _shown;
}

/// <summary>
/// The vehicles of chosen lines, or of followed runs, on a map and in a list: where they reported themselves (TLMS), else
/// where their times say they should be (<see cref="LineEstimates"/>, <see cref="RunTrack"/>). What arrives is only kept;
/// the page's tick puts both together, so rows and map change at most every two seconds.
/// </summary>
public sealed partial class VehiclesViewModel : DisposableViewModel, IQueryAttributable
{
	private const int MaxRows = 300;

	/// <summary>How long to wait for a first position of a stream that stands before saying there is none: vehicles often report only every minute or two.</summary>
	private static readonly TimeSpan EmptyAfter = TimeSpan.FromMinutes(1);

	/// <summary>How long "Connecting…" may stay up.</summary>
	private static readonly TimeSpan ConnectingFor = TimeSpan.FromSeconds(10);

	/// <summary>A vehicle that has said nothing for so long is no longer where it was.</summary>
	private static readonly TimeSpan Forgotten = TimeSpan.FromMinutes(10);

	/// <summary>How long after its last stop a run is over.</summary>
	private static readonly TimeSpan Grace = TimeSpan.FromMinutes(1);

	private readonly VehicleStreamHub _hub;
	private readonly LocalizationService _localization;
	private readonly LineEstimates _estimates;
	private readonly LegRunResolver _runs;
	private VehicleStreamSubscription? _vehicleSubscription;
	private readonly Dictionary<string, VehicleRow> _byKey = [];

	/// <summary>The last position of every vehicle of the watched lines.</summary>
	private readonly Dictionary<string, LiveVehicle> _reported = [];
	private CancellationTokenSource? _stream;
	private DateTimeOffset _startedAt;
	private bool _broken;
	private string? _note;
	private DateTimeOffset _noteAt;

	/// <summary>The picture has to be sent again whether or not a vehicle moved; else what was sent, as one number, decides.</summary>
	private bool _dirty;
	private int _sent;
	private bool _fitNext;
	private bool _started;

	// Following runs: one slot per run (the rides of a followed journey, or the one run of a leg or departure), each with
	// the vehicle matched to it and what the match is based on. _target is the first of them.
	private TrackTarget? _target;
	private readonly List<Slot> _slots = [];

	private sealed class Slot
	{
		private EstimatedRun? _estimate;

		public Slot(TrackTarget target) => Follow(target);

		public TrackTarget Target { get; private set; } = null!;

		/// <summary>The run by the clock; null while its stops have no times.</summary>
		public RunTrack? Track { get; private set; }

		/// <summary>When the times were asked for.</summary>
		public DateTimeOffset Asked { get; private set; }

		public LiveVehicle? Matched { get; set; }
		public double Score { get; set; } = double.MaxValue;
		public DateTimeOffset Seen { get; set; }

		/// <summary>The followed run ends here; the vehicle's itinerary may go on.</summary>
		public DateTimeOffset? Ends { get; private set; }

		public bool IsOver(DateTimeOffset now) => now > Ends + Grace;

		/// <summary>The run with the times of now.</summary>
		public void Follow(TrackTarget target)
		{
			Target = target;
			Asked = DateTimeOffset.UtcNow;
			Ends = target.Course.LastOrDefault(point => point.Time is not null)?.Time;

			if (RunTrack.Create(target.Itinerary ?? target.Course, target.Path, Asked) is { } track) Track = track;
		}

		/// <summary>
		/// The vehicle: where it reported itself, for as long as that is fresh; else by the times. What the last report was
		/// off by is taken along and fades: the service's times catch up with it.
		/// </summary>
		public LiveVehicle? At(DateTimeOffset now)
		{
			if (Matched is { } matched && PositionSnapping.IsFresh(matched.Time, now)) return matched;

			if (Track is not { } track || IsOver(now)) return null;

			TimeSpan off = Matched is { } last && now - last.Time < Forgotten && track.OffsetOf(last.Latitude, last.Longitude, last.Time) is { } late
				? late * (1 - (now - last.Time) / Forgotten)
				: TimeSpan.Zero;

			_estimate ??= new EstimatedRun($"run:{Target.Line}:{track.Start.ToUnixTimeSeconds()}", Target.Line, track) { Direction = Target.Direction };
			_estimate.Follow(track, off);

			return _estimate.At(now);
		}

		/// <summary>The times are worth asking for again: often while the vehicle is under way unseen, seldom before, never after.</summary>
		public bool IsDue(DateTimeOffset now) =>
			Target.Run is not null && !IsOver(now) && now - Asked >= TimeSpan.FromMinutes(
				Track is { } track && track.Start - now > TimeSpan.FromMinutes(5) ? 5 : PositionSnapping.IsFresh(Matched?.Time, now) ? 3 : 1);
	}

	private readonly Dictionary<string, LiveVehicle> _previous = [];

	// The lines of the running stream: a resume continues with them, not with whatever is typed but not started.
	private IReadOnlyList<string> _activeLines = [];

	// The way of the watched lines under the vehicles; the lines stay the same list, so the map draws them once.
	private IReadOnlyList<LineCourse> _courses = [];
	private IReadOnlyList<MapMarker> _wayMarkers = [];
	private IReadOnlyList<MapLine> _wayLines = [];

	/// <summary>When the lines' runs were asked for, and whether an answer is there.</summary>
	private DateTimeOffset _askedAt;
	private bool _asking;
	private bool _answered;

	// B5: the opt-in "you are probably here" marker. A per-run choice (off for every newly followed run),
	// foreground only: the loop takes a fix every 20 s while the page tracks a run, and only when the
	// location permission is already granted - the tracking surface never asks for it.
	private CancellationTokenSource? _positionLoop;
	private (double Latitude, double Longitude)? _myPosition;

	public VehiclesViewModel(VehicleStreamHub hub, ProviderRegistry providers, LineEstimates estimates, LegRunResolver runs)
	{
		_hub = hub;
		_localization = LocalizationService.Current;
		_estimates = estimates;
		_runs = runs;

		// Positions, lines and the followed run belong to one provider: a switch stops the stream and drops them.
		Subscribe(() => providers.SelectionChanged += OnProviderChanged,
			() => providers.SelectionChanged -= OnProviderChanged);

		// The one shared stream tells the page where it stands; the page maps it to its own texts.
		Subscribe(() => hub.StateChanged += OnHubStateChanged, () => hub.StateChanged -= OnHubStateChanged);

		StartCommand = new AsyncCommand(StartAsync);

		ToggleCommand =
			new AsyncCommand(
				async () =>
				{
					if (IsStreaming) Stop();
					else await StartAsync();
				});

		FocusCommand =
			new Command<VehicleRow>(
				row =>
				{
					if (row is not null)
					{
						FocusRequested?.Invoke(this, row.Key);
					}
				});

		ShowAllCommand =
			new AsyncCommand(
				async () =>
				{
					_target = null;
					_slots.Clear();
					ShowMyPosition = false;
					Notify(nameof(IsTracking), nameof(IsNotTracking));

					await StartAsync();
				});

		Rows.CollectionChanged +=
			(_, _) =>
			{
				Notify(nameof(CountText), nameof(HasRows));
			};
	}

	/// <summary>A new picture of the map is ready (the page hands it to the map).</summary>
	public event EventHandler<MapScene>? SceneChanged;

	/// <summary>The map should centre on this vehicle (<see cref="LiveVehicle.Key"/>).</summary>
	public event EventHandler<string>? FocusRequested;

	public AsyncCommand StartCommand { get; }

	/// <summary>The one play/pause control: stops a running stream, starts a stopped one.</summary>
	public AsyncCommand ToggleCommand { get; }

	public Command<VehicleRow> FocusCommand { get; }

	/// <summary>Leaves the followed run and shows every vehicle of its line.</summary>
	public AsyncCommand ShowAllCommand { get; }

	/// <summary>One run is followed (opened from a journey or a departure), not a whole line.</summary>
	public bool IsNotTracking => !IsTracking;

	public bool IsTracking => _target is not null;

	/// <summary>
	/// B5: snap the device position onto the stops of the run being followed and show it as "you are probably
	/// here" - only while the vehicle's own position is missing or stale (the vehicles layer's 90 s rule).
	/// </summary>
	public bool ShowMyPosition
	{
		get;
		set
		{
			if (SetProperty(ref field, value))
			{
				if (value)
				{
					_ = StartMyPositionAsync();
				}
				else
				{
					StopMyPosition();
				}
			}
		}
	} = false;

	public string TrackText =>
		_target is { } target
			? string.Format(
				CultureInfo.CurrentCulture,
				_localization.CurrentStrings.Extras.TrackFollowing,
				_slots.Count > 1
					? string.Join(" \u00B7 ", _slots.Select(slot => slot.Target.Line))
					: target.Line,
				_slots.Count > 1 ? string.Empty : target.Direction ?? string.Empty).Trim()
			: string.Empty;

	public ObservableCollection<VehicleRow> Rows { get; } = [];

	public bool HasRows => Rows.Count > 0;

	public string CountText =>
		Rows.Count == 0
			? string.Empty
			: Format.Count(_localization.CurrentStrings.Extras.LiveCount, Rows.Count);

	public string LineFilter { get; set => SetProperty(ref field, value ?? string.Empty); } = string.Empty;

	/// <summary>Entries that were not line numbers and were left out; empty when the input was fine.</summary>
	public string InputHint
	{
		get;
		private set => SetProperty(ref field, value, [nameof(HasInputHint)]);
	} = string.Empty;

	public bool HasInputHint => InputHint.Length > 0;

	public bool IsStreaming
	{
		get;
		private set => SetProperty(ref field, value, [nameof(ToggleGlyph), nameof(ToggleDescription)]);
	}

	public IconGlyph ToggleGlyph => IsStreaming ? IconGlyph.Pause : IconGlyph.Play;

	public string ToggleDescription =>
		IsStreaming ? _localization.CurrentStrings.Extras.LiveStop : _localization.CurrentStrings.Extras.LiveStart;

	public string Status
	{
		get;
		private set => SetProperty(ref field, value, [nameof(HasStatus)]);
	} = string.Empty;

	public bool HasStatus => Status.Length > 0;

	public void ApplyQueryAttributes(IDictionary<string, object> query)
	{
		if ((query.TryGetValue(Routes.TrackSet, out object? set) && set is IReadOnlyList<TrackTarget> many
				? many.Where(item => item.IsUsable).ToList()
				: query.TryGetValue(Routes.Track, out object? tracked) && tracked is TrackTarget { IsUsable: true } one
					? [one]
					: []) is { Count: > 0 } targets)
		{
			_slots.Clear();
			_slots.AddRange(targets.Select(item => new Slot(item)));

			_target = targets[0];
			LineFilter = string.Join(", ", targets.Select(item => item.Line).Distinct());

			Notify(nameof(LineFilter), nameof(IsTracking), nameof(IsNotTracking), nameof(TrackText));

			_ = StartAsync();

			return;
		}

		if (query.TryGetValue(Routes.Line, out object? value)
			&& value is string line
			&& !string.IsNullOrWhiteSpace(line))
		{
			LineFilter = line;
			OnPropertyChanged(nameof(LineFilter));

			_ = StartAsync();
		}
	}

	/// <summary>A new page shows the map: the next tick publishes the scene again.</summary>
	public void RequestScene() => _dirty = true;

	/// <summary>Called by the page's timer, only while someone looks: asks for what is due and shows where everything is now.</summary>
	public void Tick()
	{
		if (IsStreaming)
		{
			DateTimeOffset now = DateTimeOffset.UtcNow;

			_ = AskAsync(now);

			List<LiveVehicle> shown = _slots.Count > 0 ? [.. _slots.Select(slot => slot.At(now)).OfType<LiveVehicle>()] : ShownOf(now);

			ShowRows(shown);
			ShowWays();
			PublishScene(shown, now);

			if (now - _noteAt > TimeSpan.FromSeconds(6)) _note = null;

			Status = _note ?? StatusOf(now);
		}
		else
		{
			// Stopped: the positions stay, only their age goes on.
			foreach (VehicleRow row in Rows) row.Refresh();

			if (_dirty) PublishScene([.. Rows.Select(row => row.Vehicle)], DateTimeOffset.UtcNow);
		}
	}

	/// <summary>The times of the followed runs, or the runs of the watched lines, when it is time again.</summary>
	private async Task AskAsync(DateTimeOffset now)
	{
		if (_asking || _stream is not { } stream) return;

		Slot[] due = [.. _slots.Where(slot => slot.IsDue(now))];
		bool lines = _slots.Count == 0 && _activeLines.Count > 0 && now - _askedAt >= LineEstimates.Every;

		if (due.Length == 0 && !lines) return;

		_asking = true;

		try
		{
			foreach (Slot slot in due)
			{
				TrackTarget target = await _runs.RefreshAsync(slot.Target, 12, stream.Token);

				slot.Follow(target);
			}

			if (lines)
			{
				_askedAt = now;

				await _estimates.UpdateAsync(_activeLines, stream.Token);

				if (ReferenceEquals(_stream, stream)) _answered = true;
			}
		}
		catch (Exception ex) when (!stream.IsCancellationRequested)
		{
			DiagnosticLog.Write($"[Estimate] the followed run failed: {ex.Message}");

			// Not again with every tick.
			foreach (Slot slot in due) slot.Follow(slot.Target);
		}
		catch (Exception)
		{
			// Left or changed while asking, however the broken-off request shows it: the next look asks at once.
			if (lines) _askedAt = default;
		}
		finally
		{
			_asking = false;
		}
	}

	/// <summary>
	/// The watched lines: every vehicle that reported itself, and the runs nobody has heard of by their times. A line whose
	/// runs are known needs no old positions: the vehicle is among the estimates again.
	/// </summary>
	private List<LiveVehicle> ShownOf(DateTimeOffset now)
	{
		IReadOnlyList<EstimatedRun> runs = _activeLines.Count > 0 ? _estimates.Runs : [];
		HashSet<string> known = [.. runs.Select(run => run.Line)];

		foreach (LiveVehicle old in _reported.Values.Where(vehicle => now - vehicle.Time > Forgotten).ToArray()) _reported.Remove(old.Key);

		return
			[.. _reported.Values.Where(vehicle => !known.Contains(vehicle.Name) || PositionSnapping.IsFresh(vehicle.Time, now)).Take(MaxRows),
				.. EstimatedRun.Unreported(runs, _reported.Values, now)];
	}

	private void ShowRows(List<LiveVehicle> shown)
	{
		HashSet<string> keys = [.. shown.Select(vehicle => vehicle.Key)];

		for (int i = Rows.Count - 1; i >= 0; i--)
		{
			if (keys.Contains(Rows[i].Key)) continue;

			_byKey.Remove(Rows[i].Key);
			Rows.RemoveAt(i);
		}

		foreach (LiveVehicle vehicle in shown)
		{
			string key = vehicle.Key;

			if (_byKey.TryGetValue(key, out VehicleRow? row))
			{
				row.Update(vehicle);

				continue;
			}

			row = new VehicleRow(vehicle) { Owner = this };
			_byKey[key] = row;

			// By line, direction and ride: rows never change places.
			int index = 0;

			while (index < Rows.Count && Compare(Rows[index].Vehicle, vehicle) < 0) index++;

			Rows.Insert(index, row);
		}

		static int Compare(LiveVehicle a, LiveVehicle b) =>
			LineOrder.Instance.Compare(a.Name, b.Name) is not 0 and var line ? line
				: string.Compare(a.Direction, b.Direction, StringComparison.CurrentCulture) is not 0 and var direction ? direction
				: a.Run != b.Run ? a.Run.CompareTo(b.Run) : string.CompareOrdinal(a.Key, b.Key);
	}

	/// <summary>The courses of the watched lines, once they are known.</summary>
	private void ShowWays()
	{
		if (_slots.Count > 0 || _activeLines.Count == 0 || _courses.SequenceEqual(_estimates.Courses)) return;

		_courses = _estimates.Courses;

		List<MapMarker> markers = [];
		List<MapLine> lines = [];

		foreach (LineCourse course in _courses)
		{
			MapScene scene = MapScenes.FromLineCourses((List<LineCourse>)[course], fit: false);

			// Ids of their own namespace: whatever a vehicle key is built of, it is not this.
			markers.AddRange(scene.Markers.Select(marker => marker with { Id = $"c{course.LineName}:{marker.Id}" }));
			lines.AddRange(scene.Lines);
		}

		_wayMarkers = markers;
		_wayLines = lines;
		_dirty = true;
	}

	/// <summary>Why there is no vehicle; nothing while there is one.</summary>
	private string StatusOf(DateTimeOffset now)
	{
		if (Rows.Count > 0) return string.Empty;

		ExtrasStrings strings = _localization.CurrentStrings.Extras;
		TimeSpan waited = now - _startedAt;

		if (_slots.Count > 0)
		{
			if (_slots.All(slot => slot.IsOver(now))) return strings.TrackOver;

			if (_slots.Where(slot => slot.Track is { } track && track.Start > now).Select(slot => slot.Track!.Start).ToArray() is { Length: > 0 } starts)
			{
				return string.Format(CultureInfo.CurrentCulture, strings.TrackStarts, Format.Time(starts.Min()));
			}
		}
		else if (_activeLines.Count > 0)
		{
			return _answered ? strings.LiveEmpty : strings.LiveConnecting;
		}

		if (_broken || (_hub.State != VehicleStreamState.Live && waited > ConnectingFor))
		{
			// All lines at once are too many to estimate.
			return _slots.Count > 0 ? strings.LiveError : strings.LiveAskLine;
		}

		return _hub.State != VehicleStreamState.Live ? strings.LiveConnecting : waited > EmptyAfter ? strings.LiveEmpty : strings.LiveWaiting;
	}

	/// <summary>Sends the picture when something in it moved.</summary>
	private void PublishScene(List<LiveVehicle> shown, DateTimeOffset now)
	{
		// B5: the snapped dot of the device position - only for the run being ridden, and only while the
		// live marker of that run is missing or stale (a fresh vehicle position wins, the dot is not drawn).
		(double Latitude, double Longitude)? you = null;

		if (ShowMyPosition && _myPosition is { } fix && Ridden(now) is { } ridden)
		{
			you = PositionSnapping.Snap(fix.Latitude, fix.Longitude,
				(List<(double Latitude, double Longitude)>)[.. ridden.Target.Course.Select(point => (point.Latitude, point.Longitude))]);
		}

		var picture = new HashCode();

		picture.Add(you);

		foreach (LiveVehicle vehicle in shown)
		{
			// Four decimals are about ten metres: less is no movement anyone sees.
			picture.Add(vehicle.Key);
			picture.Add(Math.Round(vehicle.Latitude, 4));
			picture.Add(Math.Round(vehicle.Longitude, 4));
			picture.Add(vehicle.Delay);
		}

		foreach (Slot slot in _slots) picture.Add(slot.Asked);

		int hash = picture.ToHashCode();

		if (!_dirty && hash == _sent) return;

		_dirty = false;
		_sent = hash;

		bool fit = _fitNext && shown.Count > 0;

		if (fit) _fitNext = false;

		SceneChanged?.Invoke(this, _slots.Count > 0
			? TrackScene((List<LiveVehicle?>)[.. _slots.Select(slot => slot.At(now))], false, you)
			: new MapScene
			{
				Markers = (List<MapMarker>)[.. _wayMarkers, .. MapScenes.FromVehicles(shown, false).Markers],
				Lines = _wayLines,
				Fit = fit
			});
	}

	private MapScene TrackScene(IReadOnlyList<LiveVehicle?> vehicles, bool fit, (double Latitude, double Longitude)? you = null)
	{
		MapScene scene = MapScenes.FromTracks((List<TrackTarget>)[.. _slots.Select(slot => slot.Target)], vehicles, fit, you, _wayLines.Count > 0 ? _wayLines : null);

		_wayLines = scene.Lines;

		return scene;
	}

	/// <summary>The followed run the passenger may be on, while its vehicle says nothing of itself.</summary>
	private Slot? Ridden(DateTimeOffset now) =>
		_slots.FirstOrDefault(slot => !slot.IsOver(now)) is { } slot && !PositionSnapping.IsFresh(slot.Matched?.Time, now) ? slot : null;

	private static (IReadOnlyList<string> Lines, IReadOnlyList<string> Ignored) ParseLines(string text)
	{
		IReadOnlyList<string> names = LineIndex.NamesIn(text);

		return ((List<string>)[.. names.Where(LineIndex.IsLineQuery)], (List<string>)[.. names.Where(name => !LineIndex.IsLineQuery(name))]);
	}

	/// <summary>
	/// The page's first appearance: the vehicles are shown at once (all lines, or what a query asked for), no button
	/// press first. A stream the passenger stopped stays stopped.
	/// </summary>
	public void StartOnce()
	{
		if (!_started) _ = StartAsync();
	}

	private async Task StartAsync()
	{
		_started = true;
		Stop();

		if (IsDisposed) return;

		var cts = new CancellationTokenSource();
		_stream = cts;

		Rows.Clear();
		_byKey.Clear();
		_reported.Clear();
		_previous.Clear();
		_courses = [];
		_wayMarkers = [];
		_wayLines = [];
		_askedAt = default;
		_answered = false;
		_broken = false;
		_note = null;

		foreach (Slot slot in _slots)
		{
			slot.Matched = null;
			slot.Score = double.MaxValue;
		}

		(IReadOnlyList<string> lines, IReadOnlyList<string> ignored) = ParseLines(LineFilter);
		_activeLines = lines;

		ExtrasStrings strings = _localization.CurrentStrings.Extras;

		InputHint =
			ignored.Count == 0
				? string.Empty
				: string.Format(CultureInfo.CurrentCulture, strings.LiveInvalid, string.Join(", ", ignored));

		_startedAt = DateTimeOffset.UtcNow;
		_fitNext = true;
		_dirty = false;
		_sent = 0;

		// Following a run: its course is on the map from the start, before any position arrives.
		SceneChanged?.Invoke(
			this,
			_slots.Count > 0
				? TrackScene((List<LiveVehicle?>)[.. _slots.Select(slot => slot.At(_startedAt))], true)
				: new MapScene { Fit = false });

		IsStreaming = true;
		Status = StatusOf(_startedAt);

		// The runs are asked for at once, not with the first tick.
		_ = AskAsync(_startedAt);

		await ConnectAsync(cts);
	}

	/// <summary>
	/// Attaches to the one shared stream (the hub) and applies what arrives until it is cancelled. The
	/// reconnect ladder lives in the hub now; the line filter is applied here, client-side, because the
	/// shared stream is unfiltered - a set lookup per position.
	/// </summary>
	private async Task ConnectAsync(CancellationTokenSource cts)
	{
		// This stream's own subscription: the field may belong to the next stream by the time this one ends
		// (stop and start in one turn), and ending must not take the successor's subscription with it.
		VehicleStreamSubscription subscription = _hub.Subscribe();

		_vehicleSubscription?.Dispose();
		_vehicleSubscription = subscription;

		try
		{
			await foreach (LiveVehicle vehicle in subscription.Reader.ReadAllAsync(cts.Token))
			{
				if (cts.IsCancellationRequested || IsDisposed) return;

				if (_slots.Count > 0) ApplyTracked(vehicle);
				else if (_activeLines.Count == 0 || _activeLines.Any(line => LineCourseService.SameLine(line, vehicle.Name))) _reported[vehicle.Key] = vehicle;
			}
		}
		catch (OperationCanceledException) { }
		finally
		{
			subscription.Dispose();

			if (ReferenceEquals(_vehicleSubscription, subscription))
			{
				_vehicleSubscription = null;
			}

			if (ReferenceEquals(_stream, cts))
			{
				IsStreaming = false;
			}
		}
	}

	/// <summary>
	/// Following runs: every position of a line is scored against the course of each run on that line; the best fit
	/// is shown and kept until another vehicle fits clearly better or the shown one stops reporting.
	/// </summary>
	private void ApplyTracked(LiveVehicle vehicle)
	{
		_previous.TryGetValue(vehicle.Key, out LiveVehicle? before);

		// Keep the older position as the reference for the direction of travel until it is far enough away.
		if (before is null || RunMatcherMoved(before, vehicle))
		{
			_previous[vehicle.Key] = vehicle;
		}

		foreach (Slot slot in _slots.Where(slot => slot.Target.LineNumber == vehicle.Line))
		{
			ApplyToSlot(slot, vehicle, before);
		}
	}

	private void ApplyToSlot(Slot slot, LiveVehicle vehicle, LiveVehicle? before)
	{
		double? score = RunMatcher.Score(slot.Target, vehicle, before);

		if (slot.Matched is not null && slot.Matched.Key == vehicle.Key)
		{
			if (score is null)
			{
				// The shown vehicle no longer fits (its run ended, or noise): let another one take over.
				slot.Score = double.MaxValue;
			}
			else
			{
				slot.Score = score.Value;
				slot.Matched = vehicle;
				slot.Seen = DateTimeOffset.UtcNow;
			}

			return;
		}

		if (score is not { } value) return;

		bool stale =
			slot.Matched is null
			|| DateTimeOffset.UtcNow - slot.Seen > TimeSpan.FromSeconds(150)
			|| slot.Score == double.MaxValue;

		if (stale || value + 45 < slot.Score)
		{
			slot.Matched = vehicle;
			slot.Score = value;
			slot.Seen = DateTimeOffset.UtcNow;
		}
	}

	private static bool RunMatcherMoved(LiveVehicle from, LiveVehicle to) =>
		Math.Abs(from.Latitude - to.Latitude) * 110_540 > 25
		|| Math.Abs(from.Longitude - to.Longitude) * 70_000 > 25;

	private void OnProviderChanged(object? sender, string providerId) =>
		OnUi(() =>
		{
			Stop();

			_byKey.Clear();
			_reported.Clear();
			_previous.Clear();
			_slots.Clear();
			_target = null;
			Rows.Clear();

			// The followed run went with the provider: the page says so (it may be alive on another tab).
			ShowMyPosition = false;
			Notify(nameof(IsTracking), nameof(IsNotTracking), nameof(TrackText));
		});

	/// <summary>A stream that broke stays broken until positions come again: the attempts in between are nothing to tell.</summary>
	private void OnHubStateChanged(VehicleStreamState state) => OnUi(() =>
	{
		if (state == VehicleStreamState.Degraded) _broken = true;
		else if (state == VehicleStreamState.Live) _broken = false;
	});

	/// <summary>
	/// B5: checks the permission the nearby features already use (never asks for it from here), then keeps a
	/// fix coming while the page tracks a run. A failed fix is logged and retried on the next round.
	/// </summary>
	private async Task StartMyPositionAsync()
	{
		if (IsDisposed) return;

		PermissionStatus status;

		try
		{
			// The nearby features already use this permission; this surface only reads the answer, never asks.
			status = await Permissions.CheckStatusAsync<Permissions.LocationWhenInUse>();
		}
		catch (Exception ex)
		{
			DiagnosticLog.Write($"[Live] checking the location permission failed: {ex.Message}");

			return;
		}

		if (status != PermissionStatus.Granted)
		{
			ShowMyPosition = false;
			Status = _note = _localization.CurrentStrings.Plan.LocationPermissionDenied;
			_noteAt = DateTimeOffset.UtcNow;

			return;
		}

		StopMyPosition();

		CancellationTokenSource cts = new();
		_positionLoop = cts;

		_ = PumpMyPositionAsync(cts.Token);
	}

	private async Task PumpMyPositionAsync(CancellationToken cancellationToken)
	{
		try
		{
			while (!cancellationToken.IsCancellationRequested && ShowMyPosition && _target is not null)
			{
				try
				{
					// The dot is drawn only while the ridden run's own marker is missing or stale: no fix is taken
					// while the vehicle reports, nor while nobody looks.
					if (AppVisibility.IsShown && Ridden(DateTimeOffset.UtcNow) is not null)
					{
						var request =
							new GeolocationRequest(GeolocationAccuracy.Medium, TimeSpan.FromSeconds(10));

						Microsoft.Maui.Devices.Sensors.Location? fix =
							await Geolocation.Default.GetLocationAsync(request, cancellationToken);

						if (fix is not null)
						{
							_myPosition = (fix.Latitude, fix.Longitude);
							_dirty = true;
						}
					}
				}
				catch (Exception ex) when (ex is not OperationCanceledException)
				{
					DiagnosticLog.Write($"[Live] the device position failed: {ex.Message}");
				}

				if (!await Quietly.DelayAsync(TimeSpan.FromSeconds(20), cancellationToken)) return;
			}
		}
		catch (OperationCanceledException) { }
	}

	private void StopMyPosition()
	{
		_positionLoop?.Cancel();
		_positionLoop = null;
		_myPosition = null;
		_dirty = true;
	}

	private void Stop()
	{
		_stream?.Cancel();
		_stream = null;
		IsStreaming = false;

		StopMyPosition();
	}

	/// <summary>
	/// A page nobody looks at stops reading the stream: the subscription ends, so the hub can close its
	/// socket after the linger. The stream itself stays on - what it shows stays, only the reading pauses.
	/// </summary>
	public void PauseStream()
	{
		// The position loop is foreground-only too: a hidden page asks the GPS for nothing.
		_positionLoop?.Cancel();
		_positionLoop = null;

		if (!IsStreaming) return;

		_stream?.Cancel();
		_stream = null;
	}

	/// <summary>A page seen again continues its stream where it was: the lines it had, not what is typed but not started.</summary>
	public void ResumeStream()
	{
		if (ShowMyPosition && _target is not null && _positionLoop is null && !IsDisposed)
		{
			_ = StartMyPositionAsync();
		}

		if (!IsStreaming || _stream is not null || IsDisposed) return;

		CancellationTokenSource cts = new();
		_stream = cts;

		// The cancellation of the pause detached the subscription; ConnectAsync subscribes again, and the
		// hub reopens its socket with the first reader. What the board shows stays standing while it connects.
		_ = ConnectAsync(cts);
	}

	protected override void OnDisposing() => Stop();
}
