using System.Collections.ObjectModel;
using DDjourneys.Core.Diagnostics;
using System.Globalization;
using System.Windows.Input;
using DDjourneys.Core.Models;
using DDjourneys.Core.Services;
using DDjourneys.Core.Storage;
using DDjourneys.Core.Tracking;
using DDjourneys.Core.Tracking.Live;
using DDjourneys.Controls;
using DDjourneys.Localization;
using DDjourneys.Support;

namespace DDjourneys.Pages;

/// <summary>One choice for the live notification: automatic, or one followed journey.</summary>
public sealed class LiveOption
{
	public required string Title { get; init; }
	public required string Subtitle { get; init; }
	public required bool IsSelected { get; init; }
	public required ICommand SelectCommand { get; init; }

	public bool HasSubtitle => Subtitle.Length > 0;
}

/// <summary>One line of the extended course view: a segment heading or a stop.</summary>
public sealed class CourseRow
{
	public required bool IsHeader { get; init; }
	public required string Text { get; init; }
	public string Time { get; init; } = string.Empty;
	public string LiveTime { get; init; } = string.Empty;
	public bool IsLate { get; init; }
	public bool IsPassed { get; init; }
	public bool IsCurrent { get; init; }
	public bool IsNext { get; init; }
	public bool IsWalk { get; init; }

	/// <summary>B5: the "stay in the vehicle" hint below the stops of the ride under way.</summary>
	public bool IsHint { get; init; }

	/// <summary>A ride heading's line chip: the mode's look, outlined in the accent while the ride is under way.</summary>
	public ChipLook? Look { get; init; }

	/// <summary>A ride heading's direction, "→ Gompitz"; empty when the service names none.</summary>
	public string Towards { get; init; } = string.Empty;

	/// <summary>What a screen reader says for a heading (the walk chip shows only its minutes).</summary>
	public string Description { get; init; } = string.Empty;

	public bool HasText => Text.Length > 0;
	public bool HasTowards => Towards.Length > 0;
	public bool IsCurrentTowards => HasTowards && IsCurrent;
	public bool IsOtherTowards => HasTowards && !IsCurrent;

	/// <summary>Platform or track of a boarding/alighting stop; empty elsewhere.</summary>
	public string Detail { get; init; } = string.Empty;

	/// <summary>Countdown to the next stop ("in 3 min"); empty for every other row.</summary>
	public string Eta { get; init; } = string.Empty;

	public bool IsStop => !IsHeader;
	public bool HasDetail => Detail.Length > 0;
	public bool IsEmphasized => IsStop && (IsNext || IsCurrent);
	public bool HasEta => Eta.Length > 0;
	public bool IsRideHeader => IsHeader && !IsWalk;
	public bool IsWalkHeader => IsHeader && IsWalk;
	public bool IsCurrentStop => IsStop && IsCurrent;
	public bool IsNextStop => IsStop && IsNext;
	public bool IsPassedStop => IsStop && IsPassed && !IsCurrent && !IsNext;
	public bool IsUpcomingStop => IsStop && !IsPassed && !IsCurrent && !IsNext;

	/// <summary>The rail is drawn in the accent colour where the journey has already been.</summary>
	public bool IsRailDone => IsPassed || IsCurrent;
	public bool IsRailAhead => !IsRailDone;
	public bool HasLiveTime => LiveTime.Length > 0;
	public bool IsOnTimeLive => HasLiveTime && !IsLate;
	public double Fade => IsPassed ? 0.55 : 1.0;
}

/// <summary>One line of the message history of a followed journey: time and text.</summary>
public sealed record HistoryRow(string Time, string Text, bool IsProblem);

/// <summary>One day a followed journey can repeat on: a chip that switches it.</summary>
public sealed record RepeatDay(string Text, string Description, bool IsOn, ICommand ToggleCommand);

/// <summary>One group of the overview: all followed journeys with the same status.</summary>
public sealed class TrackedSection(string title)
{
	public string Title { get; } = title;

	/// <summary>The journeys of the section; changed in place, so only a card that reads differently is built again.</summary>
	public ObservableCollection<TrackedRow> Items { get; } = [];
}

/// <summary>Display model of one followed journey. Immutable; the list is rebuilt on every change.</summary>
/// <summary>One chip of the lines of a followed journey.</summary>
public sealed record LinePart(string Text, bool IsMark, bool IsCurrent, ChipLook? Look = null)
{
	public bool IsLine => !IsMark;
}

public sealed class TrackedRow
{
	public required string PlanId { get; init; }
	public required string Title { get; init; }
	public required string Subtitle { get; init; }

	/// <summary>Times and ends for the card header (same look as the journey card).</summary>
	public string DepartureTime { get; init; } = string.Empty;

	public string ArrivalTime { get; init; } = string.Empty;

	public string DayText { get; init; } = string.Empty;

	public string FromName { get; init; } = string.Empty;

	public string? FromPlace { get; init; }

	public string ToName { get; init; } = string.Empty;

	public string? ToPlace { get; init; }

	/// <summary>The rides as chips (a line, or the mark of a guaranteed change), in travel order.</summary>
	public required IReadOnlyList<LinePart> LineParts { get; init; }

	/// <summary>Opens the live map of the vehicles of this journey; null when its rides are not known.</summary>
	public required ICommand MapCommand { get; init; }

	public required bool HasMap { get; init; }
	public required string StatusText { get; init; }
	public required bool IsProblem { get; init; }

	/// <summary>The connection is broken (at risk or cancelled): the recovery search is offered.</summary>
	public required bool ShowReplan { get; init; }
	public required bool IsCancelled { get; init; }
	public required bool IsNormalStatus { get; init; }
	public required double Progress { get; init; }
	public required bool HasProgress { get; init; }
	public required string NextText { get; init; }
	public required string NoticeText { get; init; }
	public required bool IsExpanded { get; init; }
	public required IconGlyph ExpandIcon { get; init; }
	public required bool CanPause { get; init; }
	public required string PauseText { get; init; }
	public required string StartAlertText { get; init; }
	public required bool StartAlertOn { get; init; }
	public required string LeadText { get; init; }
	public required string ChangeAlertText { get; init; }
	public required bool ChangeAlertOn { get; init; }
	public required string ProblemAlertText { get; init; }
	public required bool ProblemAlertOn { get; init; }

	/// <summary>The days the journey can repeat on (none picked = followed once); empty in a folded card.</summary>
	public required IReadOnlyList<RepeatDay> RepeatDays { get; init; }
	public bool HasRepeatDays => RepeatDays.Count > 0;
	public required string StopText { get; init; }
	public required string AccessibilityText { get; init; }
	public required bool IsLive { get; init; }
	public required string LiveBadgeText { get; init; }
	public required bool IsFocused { get; init; }
	public required bool IsCourseVisible { get; init; }
	public required string CourseToggleText { get; init; }
	public required IReadOnlyList<CourseRow> Course { get; init; }
	public required string CourseHint { get; init; }

	public bool HasLines => LineParts.Count > 0;
	public bool HasStatus => StatusText.Length > 0;
	public bool ShowNormalStatus => IsNormalStatus && HasStatus;
	public bool HasNext => NextText.Length > 0;
	public bool HasNotice => NoticeText.Length > 0;
	public bool NoticeIsAlert => HasNotice && (IsProblem || IsCancelled);
	public bool NoticeIsInfo => HasNotice && !IsProblem && !IsCancelled;
	public bool HasCourse => Course.Count > 0;
	public bool HasCourseHint => IsCourseVisible && Course.Count == 0;

	/// <summary>
	/// Everything the card shows, as one text: two rows with the same signature look the same, and the one
	/// on screen stays. The page is rebuilt every ten seconds and on every tap that opens or closes a card;
	/// without this every card, course row and history row of every journey was built again each time.
	/// </summary>
	public string Signature =>
		field ??= string.Join(
			'\u001f',
			PlanId, Title, Subtitle, DepartureTime, ArrivalTime, DayText, FromName, FromPlace, ToName, ToPlace,
			HasMap, StatusText, IsProblem, ShowReplan, IsCancelled, IsNormalStatus,
			Math.Round(Progress, 2).ToString(System.Globalization.CultureInfo.InvariantCulture), HasProgress,
			NextText, NoticeText, IsExpanded, CanPause, PauseText, StartAlertText, StartAlertOn, LeadText,
			ChangeAlertText, ChangeAlertOn, ProblemAlertText, ProblemAlertOn, StopText, AccessibilityText,
			IsLive, LiveBadgeText, IsFocused, IsCourseVisible, CourseToggleText, CourseHint,
			DismissNoticeText, HistoryTitle,
			string.Join('\u001e', LineParts.Select(part => $"{part.Text}|{part.IsMark}|{part.IsCurrent}|{part.Look?.Fill.ToArgbHex()}")),
			string.Join('\u001e', Course.Select(row => $"{row.IsHeader}|{row.Text}|{row.Time}|{row.LiveTime}|{row.IsLate}|{row.IsPassed}|{row.IsCurrent}|{row.IsNext}|{row.IsWalk}|{row.IsHint}|{row.Detail}|{row.Eta}|{row.Towards}|{row.Description}|{row.Look?.Fill.ToArgbHex()}")),
			string.Join('\u001e', History.Select(entry => $"{entry.Time}|{entry.Text}|{entry.IsProblem}")),
			string.Join('\u001e', RepeatDays.Select(day => $"{day.Text}|{day.IsOn}")));

	public required ICommand ToggleExpandedCommand { get; init; }

	/// <summary>Find alternatives for the broken connection (the same path as the notification button).</summary>
	public required ICommand ReplanCommand { get; init; }
	public required ICommand PauseResumeCommand { get; init; }
	public required ICommand StopCommand { get; init; }
	public required ICommand ToggleStartAlertCommand { get; init; }
	public required ICommand CycleLeadCommand { get; init; }
	public required ICommand ToggleChangeAlertCommand { get; init; }
	public required ICommand ToggleProblemAlertCommand { get; init; }
	public required ICommand ToggleCourseCommand { get; init; }

	/// <summary>Hides the shown notice (swipe or the close button); a newer notice shows again.</summary>
	public required ICommand DismissNoticeCommand { get; init; }

	public required string DismissNoticeText { get; init; }

	/// <summary>Every message of the service for this journey, newest first (the reference client lists all of them).</summary>
	public required IReadOnlyList<HistoryRow> History { get; init; }

	public required string HistoryTitle { get; init; }

	public bool HasHistory => History.Count > 0;
}

/// <summary>The overview of all journeys the user follows.</summary>
public sealed partial class TrackedJourneysViewModel : DisposableViewModel, IQueryAttributable
{
	// How often fresh data is fetched depends on what is going on: a journey under way every 20 seconds, one about
	// to start every 45, otherwise every 3 minutes; after a failure sooner. Between fetches the page follows the
	// clock every 10 seconds (progress, "in progress", "arrived").
	private static readonly TimeSpan LiveRefresh = TimeSpan.FromSeconds(20);
	private static readonly TimeSpan SoonRefresh = TimeSpan.FromSeconds(45);
	private static readonly TimeSpan IdleRefresh = TimeSpan.FromMinutes(3);
	private static readonly TimeSpan RetryRefresh = TimeSpan.FromSeconds(15);
	private static readonly TimeSpan SoonWindow = TimeSpan.FromMinutes(90);

	/// <summary>How often an open course view moves on with the clock (between server polls).</summary>
	private static readonly TimeSpan CourseTick = TimeSpan.FromSeconds(10);

	private readonly IJourneyTracker _tracker;
	private readonly LegRunResolver _runs;
	private readonly AppSettings _settings;
	private readonly TrackingCallbackBridge _bridge;
	private readonly LocalizationService _localization;
	private readonly HashSet<string> _expanded = new(StringComparer.Ordinal);
	private readonly HashSet<string> _courses = new(StringComparer.Ordinal);

	private string? _focused;

	/// <summary>
	/// The rows of the last pass, by plan: a clock tick builds a row again only for a journey the clock moved
	/// (<see cref="Reconcile"/> hands back the same object for every other one). Any other reason to rebuild
	/// (an answer of the service, language, colours) starts from nothing.
	/// </summary>
	private readonly Dictionary<string, (WatchedJourney Journey, string State, TrackedRow Row)> _rows = new(StringComparer.Ordinal);

	private CancellationTokenSource? _observation;

	public TrackedJourneysViewModel(IJourneyTracker tracker, LegRunResolver runs, AppSettings settings, TrackingCallbackBridge bridge)
	{
		_tracker = tracker ?? throw new ArgumentNullException(nameof(tracker));
		_runs = runs ?? throw new ArgumentNullException(nameof(runs));
		_settings = settings ?? throw new ArgumentNullException(nameof(settings));
		_bridge = bridge ?? throw new ArgumentNullException(nameof(bridge));
		_localization = LocalizationService.Current;

		ListenToLocalization(_localization, OnLocalizationChanged);
		Subscribe(
			() => ModeColorSet.Changed += OnModeColorSetChanged,
			() => ModeColorSet.Changed -= OnModeColorSetChanged);

		RefreshCommand = new AsyncCommand(RefreshAsync, null, ShowError);
		DeleteAllCommand = new AsyncCommand(DeleteAllAsync, () => HasItems, ShowError);
		OpenPlannerCommand = new AsyncCommand(() => TabRoots.OpenAsync(Routes.Plan));

		Rebuild();
	}

	/// <summary>Asks the user to confirm (title, message); set by the page.</summary>
	public Func<string, string, Task<bool>>? Confirm { get; set; }

	public AsyncCommand RefreshCommand { get; }

	public AsyncCommand DeleteAllCommand { get; }

	/// <summary>Nothing followed yet: the way to a journey that can be (the planner).</summary>
	public AsyncCommand OpenPlannerCommand { get; }

	public ObservableCollection<TrackedSection> Sections { get; } = [];

	public bool HasItems
	{
		get;
		private set
		{
			if (SetProperty(ref field, value))
			{
				OnPropertyChanged(nameof(IsEmpty));
				DeleteAllCommand.RaiseCanExecuteChanged();
			}
		}
	}

	public bool IsEmpty => !HasItems;

	public bool IsRefreshing
	{
		get;
		set => SetProperty(ref field, value);
	}

	public string? ErrorText
	{
		get;
		private set
		{
			if (SetProperty(ref field, value))
			{
				OnPropertyChanged(nameof(HasError));
			}
		}
	}

	public bool HasError => ErrorText is not null;

	public bool NotificationsBlocked
	{
		get;
		private set => SetProperty(ref field, value);
	}

	/// <summary>Choices for the live notification; empty where the platform has none.</summary>
	public IReadOnlyList<LiveOption> LiveOptions
	{
		get;
		private set
		{
			if (SetProperty(ref field, value))
			{
				OnPropertyChanged(nameof(HasLiveOptions));
			}
		}
	} = [];

	public bool HasLiveOptions => LiveOptions.Count > 0;

	/// <summary>Raised with a plan id after <see cref="Focus"/>, once the rows exist; the page scrolls to it.</summary>
	public event EventHandler<string>? FocusRequested;

	public void ApplyQueryAttributes(IDictionary<string, object> query)
	{
		if (query.TryGetValue(Routes.FocusPlan, out object? value))
		{
			Focus(value as string);
		}
	}

	/// <summary>Opens one followed journey with its course and brings it into view.</summary>
	public void Focus(string? planId)
	{
		if (string.IsNullOrWhiteSpace(planId))
		{
			return;
		}

		_focused = planId;
		_expanded.Add(planId);
		_courses.Add(planId);

		Rebuild();

		FocusRequested?.Invoke(this, planId);
	}

	// ----- Lifetime of the page -----

	public void StartObserving()
	{
		if (_observation is not null)
		{
			return;
		}

		_observation = new CancellationTokenSource();

		_tracker.WatchedChanged += OnWatchedChanged;

		Rebuild();

		_ = AutoRefreshAsync(_observation.Token);
		_ = TickCoursesAsync(_observation.Token);
	}

	/// <summary>Open course views follow the clock; the server data itself refreshes with the tracker.</summary>
	private async Task TickCoursesAsync(CancellationToken cancellationToken)
	{
		try
		{
			while (!cancellationToken.IsCancellationRequested)
			{
				if (!await Quietly.DelayAsync(CourseTick, cancellationToken))
				{
					return;
				}

				if (AppVisibility.IsShown
					&& !IsDisposed
					&& (_courses.Count > 0 || NeedsClock()))
				{
					Rebuild(keepRows: true);
				}
			}
		}
		catch (OperationCanceledException)
		{
		}
	}

	protected override void OnDisposing() =>
		StopObserving();

	public void StopObserving()
	{
		_tracker.WatchedChanged -= OnWatchedChanged;

		_observation?.Cancel();
		_observation?.Dispose();
		_observation = null;
	}

	private async Task AutoRefreshAsync(CancellationToken cancellationToken)
	{
		try
		{
			bool first = true;

			while (!cancellationToken.IsCancellationRequested)
			{
				// The first pass always asks (the page just opened). After that, with nothing followed there is nothing to
				// fetch (a new follow brings its own data and raises WatchedChanged); after a failure the page keeps retrying.
				if (first
					|| (AppVisibility.IsShown
						&& (_tracker.Watched.Count > 0
							|| ErrorText is not null)))
				{
					await RefreshCoreAsync(poll: !first, cancellationToken);
				}

				first = false;

				NotificationsBlocked = !await _tracker.CanNotifyAsync(cancellationToken);

				if (!await Quietly.DelayAsync(NextRefreshDelay(), cancellationToken))
				{
					return;
				}
			}
		}
		catch (OperationCanceledException)
		{
		}
	}

	/// <summary>How long until the next fetch: short while something is under way or about to start.</summary>
	private TimeSpan NextRefreshDelay()
	{
		if (ErrorText is not null)
		{
			return RetryRefresh;
		}

		DateTimeOffset now = DateTimeOffset.UtcNow;
		TimeSpan delay = IdleRefresh;

		foreach (WatchedJourney journey in _tracker.Watched)
		{
			WatchedJourney current = Reconcile(journey, now);

			if (current.Status == WatchStatus.Deactivated || current.Status == WatchStatus.Recent)
			{
				continue;
			}

			if (current.Phase is TrackingPhase.InProgress or TrackingPhase.AtInterchange or TrackingPhase.AtRisk)
			{
				return LiveRefresh;
			}

			if (current.Departure is { } departure && departure - now < SoonWindow)
			{
				delay = SoonRefresh < delay ? SoonRefresh : delay;
			}
		}

		return delay;
	}

	/// <summary>Something is under way or starts soon: the rows have to follow the clock.</summary>
	private bool NeedsClock()
	{
		DateTimeOffset now = DateTimeOffset.UtcNow;

		return _tracker.Watched.Any(
			journey =>
			{
				WatchedJourney current = Reconcile(journey, now);

				return current.Status is WatchStatus.Active or WatchStatus.Planned
					&& (current.Phase != TrackingPhase.Planned
						|| (current.Departure is { } departure && departure - now < SoonWindow));
			});
	}

	/// <summary>
	/// What the clock says about a journey since the last answer of the service: a planned one whose time has come
	/// is under way, one whose arrival has passed has arrived, and the progress moves on with the time. The next
	/// answer of the service replaces all of it.
	/// </summary>
	private WatchedJourney Reconcile(WatchedJourney journey, DateTimeOffset now)
	{
		if (journey.Status is WatchStatus.Deactivated or WatchStatus.Recent
			|| journey.Phase is TrackingPhase.Cancelled or TrackingPhase.Paused or TrackingPhase.Arrived
			|| journey.Departure is not { } departure
			|| journey.Arrival is not { } arrival
			|| arrival <= departure)
		{
			return journey;
		}

		if (now >= arrival)
		{
			return journey with
			{
				Status = WatchStatus.Recent,
				Phase = TrackingPhase.Arrived,
				Progress = 1
			};
		}

		if (now < departure)
		{
			return journey;
		}

		double elapsed =
			_progressBase.TryGetValue(journey.PlanId, out (double Progress, DateTimeOffset At) known)
				? (now - known.At) / (arrival - departure)
				: 0;

		double basis =
			known.At == default
				? Math.Max(journey.Progress, (now - departure) / (arrival - departure))
				: known.Progress;

		return journey with
		{
			Status = WatchStatus.Active,
			Phase = journey.Phase == TrackingPhase.Planned ? TrackingPhase.InProgress : journey.Phase,
			Progress = Math.Clamp(basis + elapsed, 0, 0.99)
		};
	}

	/// <summary>The progress each journey had when it last changed, and when: the base for moving on with the clock.</summary>
	private readonly Dictionary<string, (double Progress, DateTimeOffset At)> _progressBase = [];

	private void NoteProgress()
	{
		DateTimeOffset now = DateTimeOffset.UtcNow;

		foreach (WatchedJourney journey in _tracker.Watched)
		{
			if (!_progressBase.TryGetValue(journey.PlanId, out (double Progress, DateTimeOffset At) known)
				|| Math.Abs(known.Progress - journey.Progress) > 0.0005)
			{
				_progressBase[journey.PlanId] = (journey.Progress, now);
			}
		}
	}

	private async Task RefreshAsync()
	{
		try
		{
			await RefreshCoreAsync(poll: false, CancellationToken.None);
		}
		finally
		{
			IsRefreshing = false;
		}
	}

	private async Task RefreshCoreAsync(bool poll, CancellationToken cancellationToken)
	{
		try
		{
			// A person's pull or retry asks everything again; the periodic pass only what is due.
			await (poll ? _tracker.PollAsync(cancellationToken) : _tracker.RefreshAsync(cancellationToken));

			ErrorText = null;
		}
		catch (OperationCanceledException)
		{
			throw;
		}
		catch (Exception ex)
		{
			ShowError(ex);
		}
	}

	// ----- Commands -----

	private async Task DeleteAllAsync()
	{
		TrackingStrings strings = _localization.CurrentStrings.Tracking;

		if (Confirm is not null && !await Confirm(strings.DeleteAll, strings.DeleteAllMessage))
		{
			return;
		}

		await _tracker.DeleteAllAsync();

		_expanded.Clear();
		_courses.Clear();
	}

	private async Task StopAsync(WatchedJourney journey)
	{
		TrackingStrings strings = _localization.CurrentStrings.Tracking;

		if (Confirm is not null && !await Confirm(strings.DeleteTitle, strings.DeleteMessage))
		{
			return;
		}

		_expanded.Remove(journey.PlanId);
		_courses.Remove(journey.PlanId);

		await _tracker.DeleteAsync(journey.PlanId);
	}

	private Task PauseResumeAsync(WatchedJourney journey) =>
		_tracker.SetActiveAsync(journey.PlanId, journey.Status == WatchStatus.Deactivated);

	private Task ChangeOptionsAsync(WatchedJourney journey, Func<WatchOptions, WatchOptions> change) =>
		_tracker.SetOptionsAsync(journey.PlanId, change(journey.Options));

	/// <summary>
	/// Switches one day of a repeating journey. The service refuses with HTTP 400 and its reason as the
	/// body ("maximum_periodic_reached": five repeating journeys at most); both are said as what they are.
	/// </summary>
	private async Task ToggleRepeatAsync(WatchedJourney journey, DayOfWeek day)
	{
		try
		{
			await ChangeOptionsAsync(journey, options => options.Toggle(day));
		}
		catch (HttpRequestException ex) when (ex.StatusCode == System.Net.HttpStatusCode.BadRequest)
		{
			TrackingStrings strings = _localization.CurrentStrings.Tracking;

			DiagnosticLog.Write($"[SCHUTZENGEL] Repeating refused: {ex.Message}");

			ErrorText =
				ex.Message.Contains("maximum_periodic_reached", StringComparison.OrdinalIgnoreCase)
					? string.Format(CultureInfo.CurrentCulture, strings.RepeatLimit, WatchOptions.MaxRepeating)
					: strings.RepeatRefused;
		}
	}

	/// <summary>The day chips of an open card: the days this journey's timetable day allows.</summary>
	private List<RepeatDay> RepeatDaysOf(WatchedJourney journey, CultureInfo culture)
	{
		if (journey.Departure is not { } departure)
		{
			return [];
		}

		IReadOnlyList<DayOfWeek>? picked = journey.Options.Weekdays;

		return
		[
			.. WatchOptions.RepeatChoices(ProviderTime.Local(departure).DayOfWeek)
				.Select(day => new RepeatDay(
					culture.DateTimeFormat.GetAbbreviatedDayName(day),
					culture.DateTimeFormat.GetDayName(day),
					picked?.Contains(day) == true,
					new AsyncCommand(() => ToggleRepeatAsync(journey, day), null, ShowError)))
		];
	}

	private void ToggleCourse(WatchedJourney journey)
	{
		if (!_courses.Remove(journey.PlanId))
		{
			_courses.Add(journey.PlanId);
		}

		Rebuild();
	}

	private Task SelectLiveAsync(string? planId) =>
		_tracker.SetPreferredLivePlanAsync(planId);

	private void ToggleExpanded(WatchedJourney journey)
	{
		if (!_expanded.Remove(journey.PlanId))
		{
			_expanded.Add(journey.PlanId);
		}

		Rebuild();
	}

	private void ShowError(Exception ex) => ErrorText = UserError.Text(ex, _settings.ShowTechnicalDetails);

	// ----- Display -----

	private void OnWatchedChanged(object? sender, EventArgs e) =>
		MainThread.BeginInvokeOnMainThread(
			() =>
			{
				NoteProgress();
				RebuildIfAlive();
			});

	private void OnLocalizationChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e) =>
		MainThread.BeginInvokeOnMainThread(RebuildIfAlive);

	private void OnModeColorSetChanged(object? sender, EventArgs e) =>
		MainThread.BeginInvokeOnMainThread(RebuildIfAlive);

	private void RebuildIfAlive()
	{
		if (!IsDisposed)
		{
			Rebuild();
		}
	}

	private void Rebuild(bool keepRows = false)
	{
		try
		{
			if (!keepRows)
			{
				_rows.Clear();
			}

			NoteProgress();

			DateTimeOffset now = DateTimeOffset.UtcNow;

			List<WatchedJourney> journeys = [.. _tracker.Watched.Select(item => Reconcile(item, now))];

			TrackingStrings strings = _localization.CurrentStrings.Tracking;

			var sections = new List<(string Title, List<TrackedRow> Rows)>();

			foreach ((WatchStatus status, string title) in new[]
			{
				(WatchStatus.Active, strings.SectionActive),
				(WatchStatus.Planned, strings.SectionPlanned),
				(WatchStatus.Deactivated, strings.SectionPaused),
				(WatchStatus.Recent, strings.SectionRecent)
			})
			{
				// One journey that cannot be shown must not hide the others (nor the whole page, as an empty list would).
				var rows = new List<TrackedRow>();

				foreach (WatchedJourney item in journeys.Where(item => item.Status == status))
				{
					try
					{
						rows.Add(RowOf(item, strings));
					}
					catch (Exception ex)
					{
						DiagnosticLog.Write($"Followed journey {item.PlanId} not shown: {ex}");
					}
				}

				if (rows.Count > 0)
				{
					sections.Add((title, rows));
				}
			}

			// In place: a section that is still there keeps its object, and inside it a card stays while it
			// reads the same (TrackedRow.Signature).
			CollectionSync.Merge(
				Sections,
				(List<TrackedSection>)[.. sections.Select(next => Sections.FirstOrDefault(shown => shown.Title == next.Title) ?? new TrackedSection(next.Title))],
				static (shown, next) => ReferenceEquals(shown, next));

			for (int i = 0; i < sections.Count; i++)
			{
				CollectionSync.Merge(
					Sections[i].Items,
					sections[i].Rows,
					static (shown, next) => shown.Signature == next.Signature);
			}

			HasItems = sections.Count > 0;

			DiagnosticLog.Write($"[Followed] {journeys.Count} journey(s) from the tracker, {sections.Count} section(s) shown");

			try
			{
				LiveOptions = CreateLiveOptions(journeys, strings);
			}
			catch (Exception ex)
			{
				DiagnosticLog.Write($"Live options not built: {ex.Message}");
			}
		}
		catch (Exception ex)
		{
			DiagnosticLog.Write($"Followed journeys display failed:\n{ex}");
		}
	}

	/// <summary>The same as chips: a line each, the mark of a guaranteed change between; the line under way is highlighted.</summary>
	private static List<LinePart> LinePartsOf(WatchedJourney journey, TrackingStrings strings)
	{
		string[] lines = [.. journey.Lines.Where(item => !string.IsNullOrWhiteSpace(item))];

		bool marks =
			journey.EnsuredChanges is { } ensured
			&& ensured.Count == lines.Length - 1;

		bool underWay = journey.Phase == TrackingPhase.InProgress;
		bool found = false;
		List<LinePart> parts = [with(capacity: lines.Length * 2)];

		// The chips look as they do on the journey card: the mode of each ride, from what was stored when the journey was
		// followed, else guessed from the line's name.
		Dictionary<string, TransitMode> modes = [];

		foreach (FollowedRide ride in FollowedRides.Load(journey.PlanId))
		{
			modes.TryAdd(ride.Line, ride.Mode);
		}

		for (int i = 0; i < lines.Length; i++)
		{
			bool current = underWay && !found && lines[i] == journey.CurrentLine;

			found |= current;

			TransitMode mode = modes.TryGetValue(lines[i], out TransitMode known) ? known : ModeGuess.OfLine(lines[i]);

			parts.Add(new LinePart(lines[i], false, current, current ? ModeChips.Marked(mode) : ModeChips.For(mode)));

			if (marks && i < journey.EnsuredChanges!.Count && journey.EnsuredChanges[i])
			{
				parts.Add(new LinePart(strings.GuaranteedChange, true, false));
			}
		}

		return parts;
	}

	/// <summary>Looks up the vehicles of the rides still to come and opens the live page following all of them.</summary>
	private async Task OpenMapAsync(WatchedJourney journey)
	{
		IReadOnlyList<FollowedRide> rides = FollowedRides.Load(journey.PlanId);

		DateTimeOffset limit = DateTimeOffset.UtcNow - TimeSpan.FromMinutes(3);

		// Rides that are over have no vehicle to look for; when all are, show them anyway.
		List<FollowedRide> pending =
			[.. rides.Where(ride => ride.Arrival is null || ride.Arrival > limit)];

		var targets = new List<TrackTarget>();

		foreach (FollowedRide ride in pending.Count > 0 ? pending : rides)
		{
			try
			{
				if (await _runs.ResolveAsync(ride.ToLeg(), ride.Line, _settings.TimeoutSeconds) is { } target)
				{
					targets.Add(target);
				}
			}
			catch (Exception ex) when (ex is not OperationCanceledException)
			{
				DiagnosticLog.Write($"Looking up the run of line {ride.Line} failed: {ex.Message}");
			}
		}

		if (targets.Count == 0)
		{
			ErrorText = _localization.CurrentStrings.Extras.TrackNoCourse;

			return;
		}

		ErrorText = null;

		// The page was left while the runs were looked up: nothing is opened on whatever is in front now.
		if (IsDisposed)
		{
			return;
		}

		await Shell.Current.GoToAsync(
			Routes.Vehicles,
			new ShellNavigationQueryParameters
			{
				[Routes.TrackSet] = (IReadOnlyList<TrackTarget>)targets
			});
	}

	/// <summary>The row of a journey: the one of the last pass while nothing it shows can have changed.</summary>
	private TrackedRow RowOf(WatchedJourney journey, TrackingStrings strings)
	{
		// An open course follows the clock and the trip data, so it is always built again.
		if (_courses.Contains(journey.PlanId))
		{
			return CreateRow(journey, strings);
		}

		// What a row shows besides the journey itself: folded or not, focus, the live choice, and the day (its label).
		string state =
			$"{_expanded.Contains(journey.PlanId)}|{_focused == journey.PlanId}|{_tracker.LivePlanId == journey.PlanId}|{Format.NowLocal().Date.Ticks}";

		if (_rows.TryGetValue(journey.PlanId, out (WatchedJourney Journey, string State, TrackedRow Row) kept)
			&& ReferenceEquals(kept.Journey, journey)
			&& kept.State == state)
		{
			return kept.Row;
		}

		TrackedRow row = CreateRow(journey, strings);

		_rows[journey.PlanId] = (journey, state, row);

		return row;
	}

	private TrackedRow CreateRow(WatchedJourney journey, TrackingStrings strings)
	{
		CultureInfo culture = CultureInfo.CurrentCulture;
		WatchOptions options = journey.Options;
		bool expanded = _expanded.Contains(journey.PlanId);

		string times = $"{Format.TimeOrDash(journey.Departure)}–{Format.TimeOrDash(journey.Arrival)}";

		string subtitle =
			journey.Departure is { } departure
				? $"{Format.DayLabel(Format.ToWall(departure).Date)}, {times}"
				: times;

		if (journey.IsPeriodic)
		{
			subtitle += $" · {strings.Periodic}";
		}

		string status =
			journey.Status switch
			{
				// The departure time is in the subtitle already: nothing new to say about a journey that has not started.
				WatchStatus.Planned when journey.Phase == TrackingPhase.Planned && journey.Departure is not null =>
					string.Empty,

				WatchStatus.Recent when journey.Phase == TrackingPhase.Arrived =>
					string.Format(culture, strings.ArrivedAt, Format.TimeOrDash(journey.Arrival)),

				_ => PhaseText(journey.Phase, strings)
			};

		// (The line under way is marked in the chips, not repeated here.)
		string next =
			journey.NextStop is { Length: > 0 } stop
				? string.Format(culture, strings.NextStop, $"{stop} {Format.TimeOrDash(journey.NextStopTime)}".Trim())
				: string.Empty;

		bool problem = journey.Phase == TrackingPhase.AtRisk;
		bool cancelled = journey.Phase == TrackingPhase.Cancelled;

		string route = $"{journey.Origin} → {journey.Destination}";

		bool live = _tracker.LivePlanId == journey.PlanId;
		bool course = _courses.Contains(journey.PlanId);
		IReadOnlyList<CourseRow> rows = course ? CreateCourse(journey, strings) : [];

		// The service names a stop "Kapellenweg, Dresden"; the place stored with the followed ends takes the city off.
		FollowedEndpoint? ends = FollowedEndpoints.Find(journey.PlanId);

		return new TrackedRow
		{
			PlanId = journey.PlanId,
			Title = route,
			Subtitle = subtitle,
			DepartureTime = Format.TimeOrDash(journey.Departure),
			ArrivalTime = Format.TimeOrDash(journey.Arrival),
			DayText =
				(journey.Departure is { } day ? Format.DayLabel(Format.ToWall(day).Date) : string.Empty)
				+ (journey.IsPeriodic ? $" · {strings.Periodic}" : string.Empty),
			FromName = StopLabel.NameFor(journey.Origin, ends?.From?.Place),
			FromPlace = StopLabel.PlaceFor(journey.Origin, ends?.From?.Place),
			ToName = StopLabel.NameFor(journey.Destination, ends?.To?.Place),
			ToPlace = StopLabel.PlaceFor(journey.Destination, ends?.To?.Place),
			LineParts = LinePartsOf(journey, strings),
			HasMap = FollowedRides.Has(journey.PlanId),
			MapCommand = new AsyncCommand(() => OpenMapAsync(journey), null, ShowError),
			StatusText = status,
			IsProblem = problem,
			ShowReplan = problem || cancelled,
			ReplanCommand = new AsyncCommand(() => _bridge.HandleActionAsync(TrackingActions.Replan, journey.PlanId), null, ShowError),
			IsCancelled = cancelled,
			IsNormalStatus = !problem && !cancelled,
			Progress = Math.Clamp(journey.Progress, 0, 1),
			HasProgress = journey.Status == WatchStatus.Active && journey.Phase is
				TrackingPhase.InProgress or TrackingPhase.AtInterchange or TrackingPhase.AtRisk,
			NextText = next,
			NoticeText = journey.LatestNotice ?? string.Empty,
			IsExpanded = expanded,
			ExpandIcon = expanded ? IconGlyph.ChevronUp : IconGlyph.ChevronDown,
			CanPause = journey.Status != WatchStatus.Recent,
			PauseText = journey.Status == WatchStatus.Deactivated ? strings.Resume : strings.Pause,
			StartAlertText = strings.AlertStart,
			StartAlertOn = options.StartAlert,
			LeadText = string.Format(culture, strings.LeadMinutes, options.StartLeadMinutes),
			ChangeAlertText = strings.AlertChange,
			ChangeAlertOn = options.ChangeAlert,
			ProblemAlertText = strings.AlertProblem,
			ProblemAlertOn = options.ProblemAlert,
			RepeatDays = expanded ? RepeatDaysOf(journey, culture) : [],
			StopText = strings.StopFollowing,
			AccessibilityText = live ? $"{route}, {subtitle}, {status}, {strings.LiveBadge}" : $"{route}, {subtitle}, {status}",
			IsLive = live,
			LiveBadgeText = strings.LiveBadge,
			IsFocused = _focused == journey.PlanId,
			IsCourseVisible = course,
			CourseToggleText = course ? strings.CourseHide : strings.CourseShow,
			Course = rows,
			CourseHint = strings.CourseNotYet,
			DismissNoticeText = strings.DismissNotice,
			HistoryTitle = strings.NoticeHistory,
			// The history shows only in an expanded card: a folded one builds no rows for it.
			History =
				expanded
					? (List<HistoryRow>)
					[.. (journey.Notices ?? [])
						.Select(item => new HistoryRow(Format.TimeOrDash(item.Time), item.Text, item.IsProblem))]
					: [],
			DismissNoticeCommand = new AsyncCommand(() => _tracker.DismissNoticeAsync(journey.PlanId), null, ShowError),
			ToggleCourseCommand = new Command(() => ToggleCourse(journey)),
			ToggleExpandedCommand = new Command(() => ToggleExpanded(journey)),
			PauseResumeCommand = new AsyncCommand(() => PauseResumeAsync(journey), null, ShowError),
			StopCommand = new AsyncCommand(() => StopAsync(journey), null, ShowError),
			ToggleStartAlertCommand =
				new AsyncCommand(
					() => ChangeOptionsAsync(journey, o => o with { StartAlert = !o.StartAlert }),
					null,
					ShowError),
			CycleLeadCommand =
				new AsyncCommand(
					() => ChangeOptionsAsync(journey, o => o with { StartLeadMinutes = NextLead(o.StartLeadMinutes) }),
					null,
					ShowError),
			ToggleChangeAlertCommand =
				new AsyncCommand(
					() => ChangeOptionsAsync(journey, o => o with { ChangeAlert = !o.ChangeAlert }),
					null,
					ShowError),
			ToggleProblemAlertCommand =
				new AsyncCommand(
					() => ChangeOptionsAsync(journey, o => o with { ProblemAlert = !o.ProblemAlert }),
					null,
					ShowError)
		};
	}

	/// <summary>"Automatic" plus every journey that can still be live (not completed, not paused).</summary>
	private List<LiveOption> CreateLiveOptions(
		IReadOnlyList<WatchedJourney> journeys,
		TrackingStrings strings)
	{
		if (!_tracker.HasLiveSurface)
		{
			return [];
		}

		List<WatchedJourney> candidates =
			[.. journeys.Where(item => item.Status is WatchStatus.Active or WatchStatus.Planned)];

		if (candidates.Count < 2 && _tracker.PreferredLivePlanId is null)
		{
			// Nothing to choose between.
			return [];
		}

		string? preferred = _tracker.PreferredLivePlanId;

		var options =
			new List<LiveOption>(candidates.Count + 1)
			{
				new()
				{
					Title = strings.LiveAutomatic,
					Subtitle = strings.LiveAutomaticHint,
					IsSelected = preferred is null,
					SelectCommand = new AsyncCommand(() => SelectLiveAsync(null), null, ShowError)
				}
			};

		foreach (WatchedJourney journey in candidates)
		{
			string planId = journey.PlanId;

			options.Add(
				new LiveOption
				{
					Title = $"{journey.Origin} → {journey.Destination}",
					Subtitle =
						journey.Departure is { } departure
							? $"{Format.DayLabel(Format.ToWall(departure).Date)}, {Format.TimeOrDash(departure)}"
							: string.Empty,
					IsSelected = preferred == planId,
					SelectCommand = new AsyncCommand(() => SelectLiveAsync(planId), null, ShowError)
				});
		}

		return options;
	}

	/// <summary>The course as flat rows: a heading per ride or walk, then its stops.</summary>
	private List<CourseRow> CreateCourse(WatchedJourney journey, TrackingStrings strings)
	{
		if (_tracker.GetTrip(journey.PlanId) is not { IsEmpty: false } trip)
		{
			return [];
		}

		List<CourseRow> rows = [];

		// The ride chips look as on the card: the mode stored when the journey was followed, else guessed from the line.
		Dictionary<string, TransitMode> modes = [];

		foreach (FollowedRide ride in FollowedRides.Load(journey.PlanId))
		{
			modes.TryAdd(ride.Line, ride.Mode);
		}

		foreach (TrackedSegment segment in trip.Segments)
		{
			if (segment.IsWalk)
			{
				// A change within the same stop and platform needs no walk row.
				if (segment.IsInPlaceChange)
				{
					continue;
				}

				rows.Add(
					new CourseRow
					{
						IsHeader = true,
						IsWalk = true,
						IsPassed = segment.IsPassed,
						IsCurrent = segment.IsCurrent,
						Text =
							segment.Duration is { } walk && walk >= TimeSpan.FromMinutes(1)
								? string.Format(CultureInfo.CurrentCulture, strings.CourseWalkMinutes, (int)Math.Round(walk.TotalMinutes))
								: string.Empty,
						Description = WalkText(segment, strings)
					});

				continue;
			}

			string line = segment.Line ?? string.Empty;
			TransitMode mode = modes.TryGetValue(line, out TransitMode known) ? known : ModeGuess.OfLine(line);
			string towards = segment.Direction is { Length: > 0 } direction ? $"\u2192 {direction}" : string.Empty;

			rows.Add(
				new CourseRow
				{
					IsHeader = true,
					IsPassed = segment.IsPassed,
					IsCurrent = segment.IsCurrent,
					Text = line,
					Towards = towards,
					Look = segment.IsCurrent ? ModeChips.Marked(mode) : ModeChips.For(mode),
					Description = towards.Length > 0 ? $"{line} {towards}" : line
				});

			for (int i = 0; i < segment.Stops.Count; i++)
			{
				TrackedStop stop = segment.Stops[i];
				TimeSpan delay = stop.Delay ?? TimeSpan.Zero;
				bool boardsOrAlights = i == 0 || i == segment.Stops.Count - 1;

				rows.Add(
					new CourseRow
					{
						IsHeader = false,
						Text = stop.Name,
						Time = Format.TimeOrDash(stop.Scheduled ?? stop.Realtime),
						LiveTime =
							stop.Realtime is { } realtime && stop.Scheduled is not null
								? Format.TimeOrDash(realtime)
								: string.Empty,
						IsLate = delay >= TimeSpan.FromMinutes(1),
						IsPassed = stop.State == TrackedStopState.Passed,
						IsCurrent = stop.State == TrackedStopState.Current,
						IsNext = stop.State == TrackedStopState.Next,
						Detail = boardsOrAlights ? PlatformText(stop, strings) : string.Empty,
						Eta = stop.State == TrackedStopState.Next ? EtaText(stop, trip.At, strings) : string.Empty
					});
			}

			// B5: below the stops of the ride under way, the plan's transfer may be unnecessary - the run itself
			// also serves the journey's destination (the tracked stop list ends at the plan's alighting stop, so
			// the hint only ever fires when the service reports the run's stops beyond it).
			// The transfer is where the plan leaves this run: the start of the next segment (the run's own list may
			// reach beyond it, which is exactly when the hint can fire); the last ride has no transfer to skip.
			if (segment.IsCurrent
				&& !segment.IsWalk
				&& segment.Stops.Count > 0
				&& !string.IsNullOrWhiteSpace(journey.Destination)
				&& trip.Segments.SkipWhile(other => !ReferenceEquals(other, segment)).Skip(1).FirstOrDefault(other => other.From is not null)?.From?.Name is { Length: > 0 } transfer
				&& StayInVehicle.After(
					(List<CourseStop>)[.. segment.Stops.Select(stop => new CourseStop(null, stop.Name, stop.Effective))],
					transferId: null,
					transferName: transfer,
					destinationId: null,
					destinationName: journey.Destination)
					is { } hint)
			{
				rows.Add(
					new CourseRow
					{
						IsHeader = false,
						IsHint = true,
						Text =
							hint.At is { } reaches
								? string.Format(
									CultureInfo.CurrentCulture,
									strings.StayInVehicleAt,
									journey.Destination,
									Format.Time(reaches))
								: string.Format(
										CultureInfo.CurrentCulture,
										strings.StayInVehicle,
										journey.Destination)
					});
			}
		}

		return rows;
	}

	private static string PlatformText(TrackedStop stop, TrackingStrings strings) =>
		string.IsNullOrWhiteSpace(stop.Platform)
			? string.Empty
			: string.Format(
				CultureInfo.CurrentCulture,
				stop.PlatformIsTrack ? strings.CourseTrack : strings.CoursePlatform,
				stop.Platform);

	/// <summary>"Walk to Hauptbahnhof, Platform 3 · 4 min".</summary>
	private static string WalkText(TrackedSegment segment, TrackingStrings strings)
	{
		CultureInfo culture = CultureInfo.CurrentCulture;
		string text = string.Format(culture, strings.CourseWalk, segment.To?.Name ?? string.Empty);

		if (segment.To is { } to && PlatformText(to, strings) is { Length: > 0 } platform)
		{
			text = $"{text}, {platform}";
		}

		if (segment.Duration is { } duration && duration >= TimeSpan.FromMinutes(1))
		{
			text = $"{text} \u00b7 {string.Format(culture, strings.CourseWalkMinutes, (int)Math.Round(duration.TotalMinutes))}";
		}

		return text;
	}

	private static string EtaText(TrackedStop stop, DateTimeOffset now, TrackingStrings strings)
	{
		if (stop.Effective is not { } time)
		{
			return string.Empty;
		}

		int minutes = (int)Math.Ceiling((time - now).TotalMinutes);

		return minutes <= 0
			? strings.CourseNow
			: string.Format(CultureInfo.CurrentCulture, strings.CourseIn, minutes);
	}

	private static int NextLead(int current)
	{
		IReadOnlyList<int> choices = WatchOptions.LeadChoices;

		foreach (int choice in choices)
		{
			if (choice > current)
			{
				return choice;
			}
		}

		return choices[0];
	}

	internal static string PhaseText(TrackingPhase phase, TrackingStrings strings) =>
		phase switch
		{
			TrackingPhase.InProgress => strings.PhaseInProgress,
			TrackingPhase.AtInterchange => strings.PhaseAtInterchange,
			TrackingPhase.AtRisk => strings.PhaseAtRisk,
			TrackingPhase.Cancelled => strings.PhaseCancelled,
			TrackingPhase.Arrived => strings.PhaseArrived,
			TrackingPhase.Paused => strings.PhasePaused,
			_ => strings.PhasePlanned
		};
}
