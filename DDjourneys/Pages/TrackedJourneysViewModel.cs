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
	/// <summary>The journey, null for "automatic".</summary>
	public string? PlanId { get; init; }

	public required string Title { get; init; }
	public required string Subtitle { get; init; }
	public required bool IsSelected { get; init; }
	public required ICommand SelectCommand { get; init; }

	/// <summary>Whether both lines read the same.</summary>
	public bool Shows(LiveOption other) =>
		PlanId == other.PlanId && Title == other.Title && Subtitle == other.Subtitle && IsSelected == other.IsSelected;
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

/// <summary>One chip of the lines of a followed journey.</summary>
public sealed record LinePart(string Text, bool IsMark, bool IsCurrent, ChipLook? Look = null)
{
	public bool IsLine => !IsMark;
}

/// <summary>One followed journey as its card shows it. Fixed but for the progress and the course, which move on by themselves.</summary>
public sealed partial class TrackedRow : ObservableObject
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

	/// <summary>The page that made the row: the card's buttons bind its commands with the row as parameter.</summary>
	public required TrackedJourneysViewModel Owner { get; init; }

	public required WatchedJourney Journey { get; init; }

	public required bool HasMap { get; init; }

	/// <summary>The vehicles are being looked up for the map: a spinner stands in for its button.</summary>
	public bool IsMapBusy { get; set => SetProperty(ref field, value, [nameof(ShowMap)]); }

	public bool ShowMap => HasMap && !IsMapBusy;
	public required string StatusText { get; init; }
	public required bool IsProblem { get; init; }

	/// <summary>The connection is broken (at risk or cancelled): the recovery search is offered.</summary>
	public required bool ShowReplan { get; init; }
	public required bool IsCancelled { get; init; }
	public required bool IsNormalStatus { get; init; }
	public double Progress { get; set => SetProperty(ref field, value); }
	public required bool HasProgress { get; init; }
	public required string NextText { get; init; }
	public required string NoticeText { get; init; }
	public required bool IsExpanded { get; init; }
	public required IconGlyph ExpandIcon { get; init; }
	public required bool CanPause { get; init; }
	public required string PauseText { get; init; }
	public required bool StartAlertOn { get; init; }
	public required string LeadText { get; init; }
	public required bool ChangeAlertOn { get; init; }
	public required bool ProblemAlertOn { get; init; }

	/// <summary>The days the journey can repeat on (none picked = followed once); empty in a folded card.</summary>
	public required IReadOnlyList<RepeatDay> RepeatDays { get; init; }
	public bool HasRepeatDays => RepeatDays.Count > 0;
	public required string AccessibilityText { get; init; }
	public required bool IsLive { get; init; }
	public required bool IsFocused { get; init; }
	public required bool IsCourseVisible { get; init; }
	public required string CourseToggleText { get; init; }

	public double CourseTurn => IsCourseVisible ? 180 : 0;

	/// <summary>The course; the same list for as long as it is unfolded, so a tick of the clock only changes the lines that differ.</summary>
	public required ObservableCollection<CourseRow> Course { get; init; }

	public bool HasLines => LineParts.Count > 0;
	public bool HasStatus => StatusText.Length > 0;
	public bool ShowNormalStatus => IsNormalStatus && HasStatus;
	public bool HasNext => NextText.Length > 0;
	public bool HasNotice => NoticeText.Length > 0;
	public bool NoticeIsAlert => HasNotice && (IsProblem || IsCancelled);
	public bool NoticeIsInfo => HasNotice && !IsProblem && !IsCancelled;
	public required bool HasCourse { get; init; }
	public bool HasCourseHint => IsCourseVisible && !HasCourse;

	/// <summary>
	/// Everything the card shows, as one text (without the progress and the course, see there): two rows with the same
	/// signature look the same, and the one on screen stays when the page is brought up to date every ten seconds.
	/// </summary>
	public string Signature =>
		field ??= string.Join(
			'\u001f',
			PlanId, Title, Subtitle, DepartureTime, ArrivalTime, DayText, FromName, FromPlace, ToName, ToPlace,
			HasMap, StatusText, IsProblem, ShowReplan, IsCancelled, IsNormalStatus,
			HasProgress, NextText, NoticeText, IsExpanded, CanPause, PauseText, StartAlertOn, LeadText, ChangeAlertOn,
			ProblemAlertOn, AccessibilityText, IsLive, IsFocused, IsCourseVisible, HasCourse,
			string.Join('\u001e', LineParts.Select(part => $"{part.Text}|{part.IsMark}|{part.IsCurrent}|{part.Look?.Fill.ToArgbHex()}")),
			string.Join('\u001e', History.Select(entry => $"{entry.Time}|{entry.Text}|{entry.IsProblem}")),
			string.Join('\u001e', RepeatDays.Select(day => $"{day.Text}|{day.IsOn}")));

	/// <summary>Every message of the service for this journey, newest first (the reference client lists all of them).</summary>
	public required IReadOnlyList<HistoryRow> History { get; init; }

	public bool HasHistory => History.Count > 0;
}

/// <summary>The overview of all journeys the user follows.</summary>
public sealed partial class TrackedJourneysViewModel : DisposableViewModel, IQueryAttributable
{
	// How often fresh data is fetched depends on what is going on: a journey under way every 30 seconds, one about
	// to start every 45, otherwise every 3 minutes; after a failure sooner. Between fetches the page follows the
	// clock every 10 seconds (progress, "in progress", "arrived").
	private static readonly TimeSpan LiveRefresh = TimeSpan.FromSeconds(30);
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

	/// <summary>The unfolded courses, by plan.</summary>
	private readonly Dictionary<string, ObservableCollection<CourseRow>> _courses = new(StringComparer.Ordinal);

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
		_tracker = tracker;
		_runs = runs;
		_settings = settings;
		_bridge = bridge;
		_localization = LocalizationService.Current;

		ListenToLocalization(_localization, () => Rebuild());
		Subscribe(() => ModeColorSet.Changed += OnModeColorSetChanged,
			() => ModeColorSet.Changed -= OnModeColorSetChanged);

		RefreshCommand = new AsyncCommand(RefreshAsync, null, ShowError);
		DeleteAllCommand = new AsyncCommand(DeleteAllAsync, () => HasItems, ShowError);
		OpenPlannerCommand = new AsyncCommand(() => TabRoots.OpenAsync(Routes.Plan));
		MapCommand = new AsyncCommand<TrackedRow>(OpenMapAsync, null, ShowError);
		ReplanCommand = new AsyncCommand<TrackedRow>(
			row => _bridge.HandleActionAsync(TrackingActions.Replan, row.PlanId), null, ShowError);
		DismissNoticeCommand =
			new AsyncCommand<TrackedRow>(row => _tracker.DismissNoticeAsync(row.PlanId), null, ShowError);
		ToggleCourseCommand = new Command<TrackedRow>(row => ToggleCourse(row.PlanId));
		ToggleExpandedCommand = new Command<TrackedRow>(row => ToggleExpanded(row.PlanId));
		PauseResumeCommand = new AsyncCommand<TrackedRow>(row => PauseResumeAsync(row.Journey), null, ShowError);
		StopCommand = new AsyncCommand<TrackedRow>(row => StopAsync(row.Journey), null, ShowError);
		ToggleStartAlertCommand = OptionCommand(o => o with { StartAlert = !o.StartAlert });
		CycleLeadCommand = OptionCommand(o => o with { StartLeadMinutes = NextLead(o.StartLeadMinutes) });
		ToggleChangeAlertCommand = OptionCommand(o => o with { ChangeAlert = !o.ChangeAlert });
		ToggleProblemAlertCommand = OptionCommand(o => o with { ProblemAlert = !o.ProblemAlert });

		Rebuild();
	}

	/// <summary>Asks the user to confirm (title, message); set by the page.</summary>
	public Func<string, string, Task<bool>>? Confirm { get; set; }

	public AsyncCommand RefreshCommand { get; }

	public AsyncCommand DeleteAllCommand { get; }

	/// <summary>Nothing followed yet: the way to a journey that can be (the planner).</summary>
	public AsyncCommand OpenPlannerCommand { get; }

	// The commands of a card; the row is the parameter (one set for the page, not eleven per card and rebuild).

	public AsyncCommand<TrackedRow> MapCommand { get; }

	/// <summary>Find alternatives for the broken connection (the same path as the notification button).</summary>
	public AsyncCommand<TrackedRow> ReplanCommand { get; }

	/// <summary>Hides the shown notice (swipe or the close button); a newer notice shows again.</summary>
	public AsyncCommand<TrackedRow> DismissNoticeCommand { get; }

	public Command<TrackedRow> ToggleCourseCommand { get; }
	public Command<TrackedRow> ToggleExpandedCommand { get; }
	public AsyncCommand<TrackedRow> PauseResumeCommand { get; }
	public AsyncCommand<TrackedRow> StopCommand { get; }
	public AsyncCommand<TrackedRow> ToggleStartAlertCommand { get; }
	public AsyncCommand<TrackedRow> CycleLeadCommand { get; }
	public AsyncCommand<TrackedRow> ToggleChangeAlertCommand { get; }
	public AsyncCommand<TrackedRow> ToggleProblemAlertCommand { get; }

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

	public bool IsRefreshing { get; set => SetProperty(ref field, value); }

	public string? ErrorText { get; private set => SetProperty(ref field, value, [nameof(HasError)]); }

	public bool HasError => ErrorText is not null;

	public bool NotificationsBlocked { get; private set => SetProperty(ref field, value); }

	/// <summary>The app cannot go on updating out of sight (iPhone with its location off).</summary>
	public bool SleepsHidden { get; private set => SetProperty(ref field, value); }

	/// <summary>Choices for the live notification; empty where the platform has none.</summary>
	public IReadOnlyList<LiveOption> LiveOptions
	{
		get;
		private set => SetProperty(ref field, value, [nameof(HasLiveOptions)]);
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
		if (string.IsNullOrWhiteSpace(planId)) return;

		_focused = planId;
		_expanded.Add(planId);
		_courses.TryAdd(planId, []);

		Rebuild();

		FocusRequested?.Invoke(this, planId);
	}

	// ----- Lifetime of the page -----

	public void StartObserving()
	{
		if (_observation is not null) return;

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
				if (!await Quietly.DelayAsync(CourseTick, cancellationToken)) return;

				// The tracker's own pass has just redrawn the page: one redraw per tick is enough.
				if (Environment.TickCount64 - _rebuiltAt < CourseTick.TotalMilliseconds * 0.8) continue;

				if (AppVisibility.IsShown && !IsDisposed && (_courses.Count > 0 || NeedsClock()))
				{
					Rebuild(keepRows: true);
				}
			}
		}
		catch (OperationCanceledException) { }
	}

	protected override void OnDisposing() => StopObserving();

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
				if (first || (AppVisibility.IsShown && (_tracker.Watched.Count > 0 || ErrorText is not null)))
				{
					await RefreshCoreAsync(poll: !first, cancellationToken);
				}

				first = false;

				NotificationsBlocked = !await _tracker.CanNotifyAsync(cancellationToken);
				SleepsHidden = !_tracker.RunsHidden && NeedsClock();

				if (!await Quietly.DelayAsync(NextRefreshDelay(), cancellationToken)) return;
			}
		}
		catch (OperationCanceledException) { }
	}

	/// <summary>How long until the next fetch: short while something is under way or about to start.</summary>
	private TimeSpan NextRefreshDelay()
	{
		if (ErrorText is not null) return RetryRefresh;

		DateTimeOffset now = DateTimeOffset.UtcNow;
		TimeSpan delay = IdleRefresh;

		foreach (WatchedJourney journey in _tracker.Watched)
		{
			WatchedJourney current = Reconcile(journey, now);

			if (current.Status == WatchStatus.Deactivated || current.Status == WatchStatus.Recent) continue;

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
			// A missed connection does not arrive: the tracker knows, and says so within seconds.
			if (journey.Phase == TrackingPhase.AtRisk) return journey;

			return journey with
			{
				Status = WatchStatus.Recent,
				Phase = TrackingPhase.Arrived,
				Progress = 1
			};
		}

		if (now < departure) return journey;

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

			if (!poll || Environment.TickCount64 - _saidAt >= SaidFor) ErrorText = null;
		}
		catch (OperationCanceledException)
		{
			throw;
		}
		catch (Exception ex)
		{
			ErrorText = UserError.Text(ex, _settings.ShowTechnicalDetails);
		}
	}

	// ----- Commands -----

	private async Task DeleteAllAsync()
	{
		TrackingStrings strings = _localization.CurrentStrings.Tracking;

		if (Confirm is not null && !await Confirm(strings.DeleteAll, strings.DeleteAllMessage)) return;

		await _tracker.DeleteAllAsync();

		_expanded.Clear();
		_courses.Clear();
	}

	private async Task StopAsync(WatchedJourney journey)
	{
		TrackingStrings strings = _localization.CurrentStrings.Tracking;

		if (Confirm is not null && !await Confirm(strings.DeleteTitle, strings.DeleteMessage)) return;

		_expanded.Remove(journey.PlanId);
		_courses.Remove(journey.PlanId);

		await _tracker.DeleteAsync(journey.PlanId);
	}

	/// <summary>
	/// What a tap changed on a card, shown at once (the service answers after a round trip and a full sync): the card
	/// shows it until the request is over, then the truth again - a failure flips it back and says why.
	/// </summary>
	private readonly Dictionary<string, WatchedJourney> _pending = [];

	private async Task ShowAtOnceAsync(WatchedJourney shown, Func<Task> request)
	{
		_pending[shown.PlanId] = shown;
		Rebuild();

		try
		{
			await request();
		}
		finally
		{
			_pending.Remove(shown.PlanId);
			Rebuild();
		}
	}

	private Task PauseResumeAsync(WatchedJourney journey)
	{
		bool resume = journey.Status == WatchStatus.Deactivated;

		WatchedJourney shown =
			resume
				? journey with
				{
					Status = journey.Departure <= DateTimeOffset.UtcNow ? WatchStatus.Active : WatchStatus.Planned,
					Phase = TrackingPhase.Planned
				}
				: journey with { Status = WatchStatus.Deactivated, Phase = TrackingPhase.Paused };

		return ShowAtOnceAsync(shown, () => _tracker.SetActiveAsync(journey.PlanId, resume));
	}

	private AsyncCommand<TrackedRow> OptionCommand(Func<WatchOptions, WatchOptions> change) =>
		new(row => ChangeOptionsAsync(row.Journey, change), null, ShowError);

	private Task ChangeOptionsAsync(WatchedJourney journey, Func<WatchOptions, WatchOptions> change)
	{
		WatchOptions options = change(journey.Options);

		return ShowAtOnceAsync(journey with { Options = options },
			() => _tracker.SetOptionsAsync(journey.PlanId, options));
	}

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

			Say(
				ex.Message.Contains("maximum_periodic_reached", StringComparison.OrdinalIgnoreCase)
					? string.Format(CultureInfo.CurrentCulture, strings.RepeatLimit, WatchOptions.MaxRepeating)
					: strings.RepeatRefused);
		}
	}

	/// <summary>The day chips of an open card: the days this journey's timetable day allows.</summary>
	private List<RepeatDay> RepeatDaysOf(WatchedJourney journey, CultureInfo culture)
	{
		if (journey.Departure is not { } departure) return [];

		IReadOnlyList<DayOfWeek>? picked = journey.Options.Weekdays;

		return
		[.. WatchOptions.RepeatChoices(ProviderTime.Local(departure).DayOfWeek)
				.Select(day => new RepeatDay(culture.DateTimeFormat.GetAbbreviatedDayName(day),
					culture.DateTimeFormat.GetDayName(day), picked?.Contains(day) == true,
					new AsyncCommand(() => ToggleRepeatAsync(journey, day), null, ShowError)))];
	}

	private void ToggleExpanded(string planId)
	{
		if (!_expanded.Remove(planId)) _expanded.Add(planId);

		Rebuild();
	}

	private void ToggleCourse(string planId)
	{
		if (!_courses.Remove(planId)) _courses.Add(planId, []);

		Rebuild();
	}

	private Task SelectLiveAsync(string? planId) => _tracker.SetPreferredLivePlanAsync(planId);

	private void ShowError(Exception ex) => Say(UserError.Text(ex, _settings.ShowTechnicalDetails));

	/// <summary>How long the answer to a tap stays at least: the periodic refresh does not wipe it before (ms).</summary>
	private const long SaidFor = 8000;

	private long _saidAt;

	private void Say(string text) => (_saidAt, ErrorText) = (Environment.TickCount64, text);

	// ----- Display -----

	private void OnWatchedChanged(object? sender, EventArgs e) => OnUi(() => Rebuild());

	private void OnModeColorSetChanged(object? sender, EventArgs e) => OnUi(() => Rebuild());

	private long _rebuiltAt;

	private void Rebuild(bool keepRows = false)
	{
		_rebuiltAt = Environment.TickCount64;

		try
		{
			if (!keepRows)
			{
				_rows.Clear();
			}

			NoteProgress();

			DateTimeOffset now = DateTimeOffset.UtcNow;

			List<WatchedJourney> journeys =
				[.. _tracker.Watched.Select(item =>
					Reconcile(_pending.TryGetValue(item.PlanId, out WatchedJourney? shown) ? shown : item, now))];

			TrackingStrings strings = _localization.CurrentStrings.Tracking;

			List<(string Title, List<TrackedRow> Rows)> sections = [];

			foreach ((WatchStatus status, string title) in new[]
			{
				(WatchStatus.Active, strings.SectionActive),
				(WatchStatus.Planned, strings.SectionPlanned),
				(WatchStatus.Deactivated, strings.SectionPaused),
				(WatchStatus.Recent, strings.SectionRecent)
			})
			{
				// One journey that cannot be shown must not hide the others (nor the whole page, as an empty list would).
				List<TrackedRow> rows = [];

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
				CollectionSync.Merge(Sections[i].Items, sections[i].Rows,
					static (shown, next) => shown.Signature == next.Signature);

				for (int row = 0; row < sections[i].Rows.Count; row++)
				{
					Sections[i].Items[row].Progress = sections[i].Rows[row].Progress;
				}
			}

			HasItems = sections.Count > 0;

			DiagnosticLog.Write($"[Followed] {journeys.Count} journey(s) from the tracker, {sections.Count} section(s) shown");

			try
			{
				List<LiveOption> options = CreateLiveOptions(journeys, strings);

				// A new list builds all its rows again: only when one reads differently.
				if (options.Count != LiveOptions.Count || options.Zip(LiveOptions).Any(pair => !pair.First.Shows(pair.Second)))
				{
					LiveOptions = options;
				}
			}
			catch (Exception ex) { DiagnosticLog.Write($"Live options not built: {ex.Message}"); }
		}
		catch (Exception ex) { DiagnosticLog.Write($"Followed journeys display failed:\n{ex}"); }
	}

	/// <summary>The same as chips: a line each, the mark of a guaranteed change between; the line under way is highlighted.</summary>
	private static List<LinePart> LinePartsOf(WatchedJourney journey, TrackingStrings strings)
	{
		string[] lines = [.. journey.Lines.Where(item => !string.IsNullOrWhiteSpace(item))];

		bool marks = journey.EnsuredChanges is { } ensured && ensured.Count == lines.Length - 1;

		bool underWay = journey.Phase == TrackingPhase.InProgress;
		bool found = false;
		List<LinePart> parts = [with(capacity: lines.Length * 2)];

		Func<string, TransitMode> modeOf = ModesOf(journey.PlanId);

		for (int i = 0; i < lines.Length; i++)
		{
			bool current = underWay && !found && lines[i] == journey.CurrentLine;

			found |= current;

			TransitMode mode = modeOf(lines[i]);

			parts.Add(new LinePart(lines[i], false, current, current ? ModeChips.Marked(mode) : ModeChips.For(mode)));

			if (marks && i < journey.EnsuredChanges!.Count && journey.EnsuredChanges[i])
			{
				parts.Add(new LinePart(strings.GuaranteedChange, true, false));
			}
		}

		return parts;
	}

	/// <summary>Looks up the vehicles of the rides still to come and opens the live page following all of them.</summary>
	private async Task OpenMapAsync(TrackedRow row)
	{
		IReadOnlyList<FollowedRide> rides = FollowedRides.Load(row.PlanId);

		DateTimeOffset limit = DateTimeOffset.UtcNow - TimeSpan.FromMinutes(3);

		// Rides that are over have no vehicle to look for; when all are, show them anyway.
		List<FollowedRide> pending = [.. rides.Where(ride => ride.Arrival is null || ride.Arrival > limit)];

		List<TrackTarget> targets;

		row.IsMapBusy = true;

		try
		{
			targets = [.. (await Task.WhenAll((pending.Count > 0 ? pending : rides).Select(ResolveAsync))).OfType<TrackTarget>()];
		}
		finally
		{
			row.IsMapBusy = false;
		}

		if (targets.Count == 0)
		{
			Say(_localization.CurrentStrings.Extras.TrackNoCourse);

			return;
		}

		ErrorText = null;

		// The page was left while the runs were looked up: nothing is opened on whatever is in front now.
		if (IsDisposed) return;

		await Panes.GoToAsync(Routes.Vehicles,
			new ShellNavigationQueryParameters { [Routes.TrackSet] = (IReadOnlyList<TrackTarget>)targets }, this);
	}

	private async Task<TrackTarget?> ResolveAsync(FollowedRide ride)
	{
		try
		{
			return await _runs.ResolveAsync(ride.ToLeg(), ride.Line, _settings.TimeoutSeconds);
		}
		catch (Exception ex) when (ex is not OperationCanceledException)
		{
			DiagnosticLog.Write($"Looking up the run of line {ride.Line} failed: {ex.Message}");

			return null;
		}
	}

	/// <summary>The row of a journey: the one of the last pass while nothing it shows can have changed.</summary>
	private TrackedRow RowOf(WatchedJourney journey, TrackingStrings strings)
	{
		// An open course follows the clock and the trip data.
		if (_courses.TryGetValue(journey.PlanId, out ObservableCollection<CourseRow>? course))
		{
			CollectionSync.Merge(course, CreateCourse(journey, strings), static (shown, next) => shown == next);
		}

		// What a row shows besides the journey itself: what is unfolded, focus, the live choice, and the day (its label).
		string state =
			$"{_expanded.Contains(journey.PlanId)}|{course?.Count}|{_focused == journey.PlanId}|{_tracker.LivePlanId == journey.PlanId}|{Format.NowLocal().Date.Ticks}";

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

		string from = Format.TimeOrDash(journey.Departure);
		string to = Format.TimeOrDash(journey.Arrival);
		string day = journey.Departure is { } departure ? Format.DayLabel(Format.ToWall(departure).Date) : string.Empty;
		string periodic = journey.IsPeriodic ? $" · {strings.Periodic}" : string.Empty;
		string subtitle = (day.Length > 0 ? $"{day}, {from}–{to}" : $"{from}–{to}") + periodic;

		string status =
			journey.Status switch
			{
				// The departure time is in the subtitle already: nothing new to say about a journey that has not started.
				WatchStatus.Planned when journey.Phase == TrackingPhase.Planned && journey.Departure is not null =>
					string.Empty,
				// The section says it.
				WatchStatus.Active when journey.Phase == TrackingPhase.InProgress => string.Empty,
				WatchStatus.Recent when journey.Phase == TrackingPhase.Arrived =>
					string.Format(culture, strings.ArrivedAt, to),
				_ => PhaseText(journey.Phase, strings)
			};

		// (The line under way is marked in the chips, not repeated here.)
		string next =
			journey.NextStop is { Length: > 0 } stop
				? string.Format(culture, strings.NextStop, $"{stop} {Format.TimeOrDash(journey.NextStopTime)}".Trim())
				: string.Empty;

		bool problem = journey.Phase == TrackingPhase.AtRisk;
		bool cancelled = journey.Phase == TrackingPhase.Cancelled;

		(string origin, string destination) = EndsOf(journey);
		string route = $"{origin} → {destination}";

		bool live = _tracker.LivePlanId == journey.PlanId;
		bool isCourseVisible = _courses.TryGetValue(journey.PlanId, out ObservableCollection<CourseRow>? course);

		// The service names a stop "Kapellenweg, Dresden"; the place stored with the followed ends takes the city off.
		FollowedEndpoint? ends = FollowedEndpoints.Find(journey.PlanId);

		return new TrackedRow
		{
			PlanId = journey.PlanId,
			Title = route,
			Subtitle = subtitle,
			DepartureTime = from,
			ArrivalTime = to,
			DayText = day + periodic,
			FromName = StopLabel.NameFor(origin, ends?.From?.Place),
			FromPlace = StopLabel.PlaceFor(origin, ends?.From?.Place),
			ToName = StopLabel.NameFor(destination, ends?.To?.Place),
			ToPlace = StopLabel.PlaceFor(destination, ends?.To?.Place),
			LineParts = LinePartsOf(journey, strings),
			HasMap = FollowedRides.Has(journey.PlanId),
			StatusText = status,
			IsProblem = problem,
			ShowReplan = problem || cancelled,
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
			StartAlertOn = options.StartAlert,
			LeadText = string.Format(culture, strings.LeadMinutes, options.StartLeadMinutes),
			ChangeAlertOn = options.ChangeAlert,
			ProblemAlertOn = options.ProblemAlert,
			RepeatDays = expanded ? RepeatDaysOf(journey, culture) : [],
			AccessibilityText = live ? $"{route}, {subtitle}, {status}, {strings.LiveBadge}" : $"{route}, {subtitle}, {status}",
			IsLive = live,
			IsFocused = _focused == journey.PlanId,
			IsCourseVisible = isCourseVisible,
			CourseToggleText = isCourseVisible ? strings.CourseHide : strings.CourseShow,
			Course = course ?? [],
			HasCourse = course?.Count > 0,
			// The history shows only in an expanded card: a folded one builds no rows for it.
			History =
				expanded
					? (List<HistoryRow>)
					[.. (journey.Notices ?? [])
						.Select(item => new HistoryRow(Format.TimeOrDash(item.Time), item.Text, item.IsProblem))]
					: [],
			Owner = this,
			Journey = journey
		};
	}

	/// <summary>
	/// Where the journey starts and ends, walks included, as its times do: the service follows vehicles and names their stops.
	/// </summary>
	private static (string Origin, string Destination) EndsOf(WatchedJourney journey)
	{
		FollowedWalk? walks = FollowedWalks.Load(journey.PlanId);

		return (walks is { LeadSeconds: > 0, From: { Length: > 0 } from } ? from : journey.Origin,
			walks is { TrailSeconds: > 0, To: { Length: > 0 } to } ? to : journey.Destination);
	}

	/// <summary>"Automatic" plus every journey that can still be live (not completed, not paused).</summary>
	private List<LiveOption> CreateLiveOptions(IReadOnlyList<WatchedJourney> journeys,
		TrackingStrings strings)
	{
		if (!_tracker.HasLiveSurface) return [];

		List<WatchedJourney> candidates =
			[.. journeys.Where(item => item.Status is WatchStatus.Active or WatchStatus.Planned)];

		if (candidates.Count < 2 && _tracker.PreferredLivePlanId is null)
		{
			// Nothing to choose between.
			return [];
		}

		string? preferred = _tracker.PreferredLivePlanId;

		List<LiveOption> options =
			[
				with(capacity: candidates.Count + 1),
				new()
				{
					Title = strings.LiveAutomatic,
					Subtitle = strings.LiveAutomaticHint,
					IsSelected = preferred is null,
					SelectCommand = new AsyncCommand(() => SelectLiveAsync(null), null, ShowError)
				}];

		foreach (WatchedJourney journey in candidates)
		{
			string planId = journey.PlanId;
			(string origin, string destination) = EndsOf(journey);

			options.Add(
				new LiveOption
				{
					PlanId = planId,
					Title = $"{origin} → {destination}",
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
		if (_tracker.GetTrip(journey.PlanId) is not { IsEmpty: false } trip) return [];

		List<CourseRow> rows = [];

		Func<string, TransitMode> modeOf = ModesOf(journey.PlanId);

		foreach (TrackedSegment segment in trip.Segments)
		{
			if (segment.IsWalk)
			{
				// A change within the same stop and platform needs no walk row.
				if (segment.IsInPlaceChange) continue;

				// The walks at both ends have a row for the place they start from or lead to; between rides the stops stand there.
				if (rows.Count == 0 && segment.From is { } start) rows.Add(StopRow(start, string.Empty, trip.At, strings));

				string minutes = WalkMinutes(segment, strings);

				// A walk nobody knows the length of: the time at the change says how much there is, as on the journey page.
				string wait = minutes.Length == 0 && segment is { From.Effective: { } off, To.Effective: { } on }
					? Format.Wait(on - off, spare: false, _localization.CurrentStrings.Journey)
					: string.Empty;
				string walk = WalkText(segment, strings);

				rows.Add(new CourseHeading(segment.IsPassed, segment.IsPassed || segment.IsCurrent, true, minutes, wait,
					ModeChips.Walk, wait.Length > 0 ? $"{walk} \u00b7 {wait}" : walk));

				if (ReferenceEquals(segment, trip.Segments[^1]) && segment.To is { } goal) rows.Add(StopRow(goal, string.Empty, trip.At, strings));

				continue;
			}

			string line = segment.Line ?? string.Empty;
			TransitMode mode = modeOf(line);
			string towards = segment.Direction is { Length: > 0 } direction ? $"\u2192 {direction}" : string.Empty;

			rows.Add(new CourseHeading(segment.IsPassed, segment.IsPassed || segment.IsCurrent, false, line, towards,
				segment.IsCurrent ? ModeChips.Marked(mode) : ModeChips.For(mode), towards.Length > 0 ? $"{line} {towards}" : line, HasRail: rows.Count > 0));

			for (int i = 0; i < segment.Stops.Count; i++)
			{
				TrackedStop stop = segment.Stops[i];
				bool boardsOrAlights = i == 0 || i == segment.Stops.Count - 1;

				rows.Add(StopRow(stop, boardsOrAlights ? PlatformText(stop, strings) : string.Empty, trip.At, strings));
			}

			// The ride under way may reach the destination itself, which makes the change unnecessary. Only when the
			// service lists stops behind the one the plan changes at (the start of the next segment).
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
				rows.Add(new CourseHint(hint.At is { } reaches
					? string.Format(CultureInfo.CurrentCulture, strings.StayInVehicleAt, journey.Destination, Format.Time(reaches))
					: string.Format(CultureInfo.CurrentCulture, strings.StayInVehicle, journey.Destination)));
			}
		}

		if (rows.FindIndex(row => row is CourseStopRow) is >= 0 and int first) rows[first] = (CourseStopRow)rows[first] with { HasRailAbove = false };

		if (rows.Count > 0 && rows[^1] is CourseStopRow last) rows[^1] = last with { HasRailBelow = false };

		return rows;
	}

	private static CourseStopRow StopRow(TrackedStop stop, string platform, DateTimeOffset now, TrackingStrings strings) =>
		new(stop.State == TrackedStopState.Passed, stop.State == TrackedStopState.Current, stop.State == TrackedStopState.Next,
			Format.TimeOrDash(stop.Effective), Format.Delay(stop.Delay), Format.IsOnTime(stop.Delay), stop.Name, platform,
			stop.State == TrackedStopState.Next ? EtaText(stop, now, strings) : string.Empty);

	private static string PlatformText(TrackedStop stop, TrackingStrings strings) =>
		string.IsNullOrWhiteSpace(stop.Platform) ? string.Empty : string.Format(CultureInfo.CurrentCulture,
				stop.PlatformIsTrack ? strings.CourseTrack : strings.CoursePlatform, stop.Platform);

	/// <summary>"Walk to Hauptbahnhof, Platform 3 · 4 min".</summary>
	private static string WalkText(TrackedSegment segment, TrackingStrings strings)
	{
		CultureInfo culture = CultureInfo.CurrentCulture;
		string text = string.Format(culture, strings.CourseWalk, segment.To?.Name ?? string.Empty);

		if (segment.To is { } to && PlatformText(to, strings) is { Length: > 0 } platform)
		{
			text = $"{text}, {platform}";
		}

		return WalkMinutes(segment, strings) is { Length: > 0 } minutes ? $"{text} \u00b7 {minutes}" : text;
	}

	/// <summary>"4 min", empty under a minute.</summary>
	private static string WalkMinutes(TrackedSegment segment, TrackingStrings strings) =>
		segment.Duration is { } walk && walk >= TimeSpan.FromMinutes(1)
			? string.Format(CultureInfo.CurrentCulture, strings.CourseWalkMinutes, (int)Math.Round(walk.TotalMinutes))
			: string.Empty;

	/// <summary>
	/// The mode of a ride's line as stored when the journey was followed, else guessed from its name: the chips look as
	/// they do on the journey card.
	/// </summary>
	private static Func<string, TransitMode> ModesOf(string planId)
	{
		Dictionary<string, TransitMode> modes = [];

		foreach (FollowedRide ride in FollowedRides.Load(planId)) modes.TryAdd(ride.Line, ride.Mode);

		return line => modes.TryGetValue(line, out TransitMode known) ? known : ModeGuess.OfLine(line);
	}

	private static string EtaText(TrackedStop stop, DateTimeOffset now, TrackingStrings strings)
	{
		if (stop.Effective is not { } time) return string.Empty;

		int minutes = (int)Math.Ceiling((time - now).TotalMinutes);

		return minutes <= 0
			? strings.CourseNow
			: string.Format(CultureInfo.CurrentCulture, strings.CourseIn, minutes);
	}

	private static int NextLead(int current) =>
		WatchOptions.LeadChoices.FirstOrDefault(choice => choice > current, WatchOptions.LeadChoices[0]);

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
