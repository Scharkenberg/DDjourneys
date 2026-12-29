using DDjourneys.Core.Diagnostics;
using System.Collections.ObjectModel;
using System.Globalization;
using DDjourneys.Contract;
using DDjourneys.Core.Models;
using DDjourneys.Core.Providers;
using DDjourneys.Core.Providers.Abstractions;
using DDjourneys.Core.Services;
using DDjourneys.Core.Tracking;
using DDjourneys.Localization;
using DDjourneys.Support;
using DDjourneys.Support.Sharing;

namespace DDjourneys.Pages;

public sealed partial class JourneyViewModel :
	DisposableViewModel,
	IQueryAttributable
{
	private readonly AppSettings _settings;
	private readonly LocalizationService _localization;
	private readonly IJourneyTracker _tracker;
	private readonly ContractSession _contract;
	private CancellationTokenSource? _trackingObservation;

	private Journey? _journey;
	private JourneyQuery? _query;
	private readonly JourneyService _journeys;
	private CancellationTokenSource? _alternative;

	/// <summary>The journey as searched, once a leg alternative replaced it: following the alternative replaces a followed original.</summary>
	private Journey? _alternativeOf;

	private readonly ProviderRegistry _providers;

	private readonly LegRunResolver _runs;

	private readonly FareBorrower _fareBorrower;

	private readonly JourneyRefresher _refresher;

	private readonly WalkDirections _directions;

	/// <summary>Tickets borrowed from another interface (a provider that quotes none): per journey, or per part of a joined one, by timetable identity (a refresh makes new objects).</summary>
	private Dictionary<string, IReadOnlyList<JourneyFare>> _borrowedFares = [];

	private CancellationTokenSource? _borrowing;

	/// <summary>Saves (and removes) the connection this journey belongs to; empty when it was opened without a search.</summary>
	public RouteBookmark Bookmark { get; }

	public JourneyViewModel(AppSettings settings, IJourneyTracker tracker, ProviderRegistry providers,
		ContractSession contract, JourneyService journeys, PlaceStore places, LegRunResolver runs,
		FareBorrower fareBorrower, JourneyRefresher refresher, WalkDirections directions)
	{
		_refresher = refresher;
		_directions = directions;
		_runs = runs;
		_fareBorrower = fareBorrower;

		Bookmark = new RouteBookmark(places, () => _query is { } asked ? new RoutePair(asked.From, asked.To, asked.Stopovers) : null,
			hideWhenUnavailable: true);

		_journeys = journeys;

		_providers = providers;

		_settings = settings;
		_tracker = tracker;
		_contract = contract;

		_localization = LocalizationService.Current;

		ListenToLocalization(_localization, RefreshLocalizedDisplay);

		Subscribe(() => SimpleMode.Changed += OnSimpleModeChanged,
			() => SimpleMode.Changed -= OnSimpleModeChanged);

		ToggleStopsCommand = new Command<LegRow>(ToggleStops);

		ToggleDirectionsCommand = new Command<WalkPathRow>(row => _ = ToggleDirectionsAsync(row));
		WalkMapCommand = new AsyncCommand<WalkPathRow>(OpenWalkMapAsync);

		ToggleFaresCommand = new Command(() => FaresExpanded = HasFares && !FaresExpanded);

		ShowZonePlanCommand = new AsyncCommand(ShowZonePlanAsync);

		OpenFareCommand =
			new AsyncCommand<FareRow>(
				row => row.Link is { } link ? Launcher.Default.OpenAsync(link) : Task.CompletedTask);

		// An on-demand leg (Anruf-Linien-Bus / alita): the booking link its data carries, or the page of
		// the transport authority (OnDemandBooking). The app books nothing itself.
		OpenBookingCommand =
			new AsyncCommand<OnDemandRow>(
				row => row?.Link is { } booking ? Launcher.Default.OpenAsync(booking) : Task.CompletedTask);

		ShareCommand = new AsyncCommand(ShareAsync);
		OpenFollowedCommand = new AsyncCommand(OpenFollowedAsync, null, ShowTrackingError);
		OpenExpertCommand = new AsyncCommand(OpenExpertAsync);
		HandOffCommand = new AsyncCommand(HandOffAsync);

		LegEarlierCommand = new AsyncCommand<LegRow>(row => ShowAlternativeAsync(row.Source, previous: true));

		LegLaterCommand = new AsyncCommand<LegRow>(row => ShowAlternativeAsync(row.Source, previous: false));

		NextRideCommand = new AsyncCommand<WalkPathRow>(row => ShowAlternativeAsync(row.RideAfter, previous: false, row.Arrives + (row.Walk ?? TimeSpan.Zero)));

		OpenDocumentCommand = new AsyncCommand(OpenDocumentAsync);

		ShowLiveCommand = new AsyncCommand<LegRow>(ShowLiveAsync);

		OpenMapCommand = new AsyncCommand(OpenMapAsync);

		RefreshCommand = new AsyncCommand(RefreshAsync);

		Actions =
			new JourneyActions
			{
				PdfCommand = OpenDocumentCommand,
				HandOffCommand = HandOffCommand,
				FollowCommand = new AsyncCommand(ToggleFollowAsync, null, ShowTrackingError),
				PauseCommand = new AsyncCommand(TogglePauseAsync, null, ShowTrackingError),
				NoticesCommand = new Command(() => ScrollToNotices?.Invoke())
			};

		Subscribe(() => _contract.Changed += OnContractChanged, () => _contract.Changed -= OnContractChanged);
	}

	/// <summary>
	/// Set when the journey could not be displayed;
	/// the page shows it instead of crashing.
	/// </summary>
	public string? LoadError { get; private set => SetProperty(ref field, value, [nameof(HasError)]); }

	public bool HasError => LoadError is not null;

	public Command<LegRow> ToggleStopsCommand { get; }

	/// <summary>Unfolds the turn-by-turn directions of a walk (loaded the first time).</summary>
	public Command<WalkPathRow> ToggleDirectionsCommand { get; }

	public AsyncCommand<WalkPathRow> WalkMapCommand { get; }

	public AsyncCommand ShareCommand { get; }

	public AsyncCommand OpenFollowedCommand { get; }

	public AsyncCommand OpenExpertCommand { get; }

	/// <summary>Hands this journey back to the app that asked for a pick (contract).</summary>
	public AsyncCommand HandOffCommand { get; }

	/// <summary>Replaces a ride by the previous alternative the provider knows (tr/prevnextmove).</summary>
	public AsyncCommand<LegRow> LegEarlierCommand { get; }

	public AsyncCommand<LegRow> LegLaterCommand { get; }

	/// <summary>The next ride that can still be reached after a change that is too short.</summary>
	public AsyncCommand<WalkPathRow> NextRideCommand { get; }

	/// <summary>Opens the live page for the line of a ride.</summary>
	public AsyncCommand<LegRow> ShowLiveCommand { get; }

	/// <summary>Shows the whole journey on a map.</summary>
	public AsyncCommand OpenMapCommand { get; }

	/// <summary>Shows the same journey with its current times (pull to refresh and the toolbar button).</summary>
	public AsyncCommand RefreshCommand { get; }

	public bool IsRefreshing { get; private set => SetProperty(ref field, value); }

	/// <summary>Opens the printable version of the journey (tr/trippdf).</summary>
	public AsyncCommand OpenDocumentCommand { get; }

	/// <summary>
	/// A single ride can be swapped for the previous or next one: by the provider's own continuation when it has one,
	/// otherwise by searching again (every provider), so the buttons are there for every journey with a ride.
	/// </summary>
	public bool HasLegAlternatives =>
		_query is not null && _journey is { } journey && journey.Legs.Any(leg => leg.IsRide);

	/// <summary>The journey's actions as icons for its overview card.</summary>
	public JourneyActions Actions { get; }

	/// <summary>Set by the page: brings the notices into view (the badge in the card).</summary>
	public Action? ScrollToNotices { get; set; }

	/// <summary>Following failed or is unavailable: the message stands alone (a followed journey shows it in its strip).</summary>
	public bool ShowTrackingProblem => !IsFollowed && !string.IsNullOrWhiteSpace(TrackingStatus);

	private void RefreshActions()
	{
		JourneyStrings journey = _localization.CurrentStrings.Journey;
		TrackingStrings tracking = _localization.CurrentStrings.Tracking;

		Actions.HasPdf = HasDocument;
		Actions.HasHandOff = IsHandOffAvailable;
		Actions.CanFollow = IsTrackingAvailable;
		Actions.IsFollowed = IsFollowed;
		Actions.CanPause = CanPause;
		Actions.IsPaused = IsPaused;

		Actions.PdfDescription = journey.OpenPdf;
		Actions.HandOffDescription = journey.HandOff;
		Actions.FollowDescription = IsFollowed ? tracking.StopFollowing : journey.FollowJourney;
		Actions.PauseDescription = IsPaused ? tracking.Resume : journey.DeactivateTracking;

		Actions.Touch();
	}

	/// <summary>The bell flips with the tap; the service's answer (or a failure) sets the truth afterwards.</summary>
	private async Task ToggleFollowAsync()
	{
		bool follow = !IsFollowed;

		Actions.IsFollowed = follow;

		try
		{
			await (follow ? FollowJourneyAsync() : StopFollowingAsync());
		}
		finally
		{
			UpdateFollowState();
		}
	}

	private async Task TogglePauseAsync()
	{
		if (!(IsPaused || CanPause)) return;

		Actions.IsPaused = !IsPaused;

		try
		{
			await SetPausedAsync(!IsPaused);
		}
		finally
		{
			UpdateFollowState();
		}
	}

	public bool HasDocument =>
		_query is not null
		&& _journey is not null
		&& _providers.Supports(ProviderCapabilities.JourneyExtras)
		&& _journeys.GetJourneyDocumentUri(_query, _journey) is not null;

	/// <summary>Result of the last alternative lookup ("shown", "none found"); empty otherwise.</summary>
	public string AlternativeStatus
	{
		get;
		private set => SetProperty(ref field, value, [nameof(HasAlternativeStatus)]);
	} = string.Empty;

	public bool HasAlternativeStatus => AlternativeStatus.Length > 0;

	/// <summary>True while another app waits for the user to choose a journey.</summary>
	public bool IsHandOffAvailable => _contract.IsPicking && _journey is not null;

	/// <summary>Why the hand-over failed; empty otherwise.</summary>
	public string HandOffStatus
	{
		get;
		private set => SetProperty(ref field, value, [nameof(HasHandOffStatus)]);
	} = string.Empty;

	public bool HasHandOffStatus => HandOffStatus.Length > 0;

	private void OnContractChanged(object? sender, EventArgs e) =>
		OnUi(() =>
		{
			OnPropertyChanged(nameof(IsHandOffAvailable));

			RefreshActions();
		});

	private async Task HandOffAsync()
	{
		if (_journey is null) return;

		HandOffStatus = string.Empty;

		HandOffResult result = await _contract.HandOffAsync(_journey);

		if (result != HandOffResult.Sent)
		{
			HandOffStatus = _localization.CurrentStrings.Journey.HandOffFailed;
		}

		OnPropertyChanged(nameof(IsHandOffAvailable));

		RefreshActions();
	}

	/// <summary>The technical-details icon in the page header shows only while the expert view is enabled.</summary>
	public bool ExpertViewEnabled => _settings.ExpertView;

	public bool IsTrackingAvailable =>
		_tracker.IsAvailable && _providers.Supports(ProviderCapabilities.Tracking);

	/// <summary>The watchlist entry of this journey, if the user follows it.</summary>
	public bool IsFollowed => _followed is not null;

	public bool IsPaused => _followed?.Status == WatchStatus.Deactivated;

	public bool CanPause => IsFollowed && !IsPaused && _followed?.Status != WatchStatus.Recent;

	public bool CanFollow => IsTrackingAvailable && !IsFollowed;

	public string? TrackingStatus
	{
		get;
		private set => SetProperty(ref field, value, [nameof(ShowTrackingProblem)]);
	}

	private WatchedJourney? _followed;

	/// <summary>Starts listening for watchlist changes while the page is visible.</summary>
	public void StartObservingTracking()
	{
		if (_trackingObservation is not null || !_tracker.IsAvailable) return;

		_trackingObservation = new CancellationTokenSource();

		_tracker.WatchedChanged += OnWatchedChanged;

		UpdateFollowState();

		_ = LoadFollowStateAsync(_trackingObservation.Token);
	}

	protected override void OnDisposing()
	{
		_alternative?.Cancel();
		StopObservingTracking();
	}

	/// <summary>The page's clock: rides that have started or ended since the last tick change their state.</summary>
	public void TickClock()
	{
		foreach (LegRow row in Rows.OfType<LegRow>())
		{
			row.RefreshActive();
		}

		_ = FollowRealityAsync();
	}

	/// <summary>When the journey on screen was put there or asked for again.</summary>
	private long _askedAt;

	/// <summary>
	/// Around the time of the journey its rides are asked for quietly once a minute while the page shows (one small request
	/// per ride that is not over). Nothing is searched, and the page is built anew only for news. When no answer has come
	/// for some minutes the status line says from when the times are.
	/// </summary>
	private async Task FollowRealityAsync()
	{
		if (_journey is not { Departure: { } departure, Arrival: { } arrival } current || _alternative is not null || IsRefreshing) return;

		DateTimeOffset now = DateTimeOffset.UtcNow;

		if (now < departure.AddMinutes(-45) || now > arrival || Environment.TickCount64 - _askedAt < 60_000) return;

		_askedAt = Environment.TickCount64;

		try
		{
			Journey? fresh = await _refresher.RefreshAsync(current, _settings.TimeoutSeconds);

			if (IsDisposed || IsRefreshing || !ReferenceEquals(_journey, current)) return;

			if (fresh is null)
			{
				SayAge();

				return;
			}

			_answeredAt = DateTimeOffset.UtcNow;

			if (_saysAge) AlternativeStatus = string.Empty;

			_saysAge = false;

			if (HasNews(current, fresh)) Load(fresh);
		}
		catch (Exception ex)
		{
			DiagnosticLog.Write($"[Journey] quiet refresh failed: {ex.Message}");

			if (!IsDisposed && ReferenceEquals(_journey, current)) SayAge();
		}
	}

	private DateTimeOffset _answeredAt;
	private bool _saysAge;

	private void SayAge()
	{
		if (DateTimeOffset.UtcNow - _answeredAt < TimeSpan.FromMinutes(3) || (HasAlternativeStatus && !_saysAge)) return;

		AlternativeStatus = string.Format(CultureInfo.CurrentCulture, _localization.CurrentStrings.Tracking.AsOf, Format.Stamp(_answeredAt));
		_saysAge = true;
	}

	private static bool HasNews(Journey shown, Journey fresh) =>
		shown.Legs.Count != fresh.Legs.Count
			|| shown.Legs.Zip(fresh.Legs).Any(
				static pair => pair.First.RealtimeDeparture != pair.Second.RealtimeDeparture
					|| pair.First.RealtimeArrival != pair.Second.RealtimeArrival
					|| pair.First.IsCancelled != pair.Second.IsCancelled
					|| pair.First.DeparturePlatform != pair.Second.DeparturePlatform
					|| pair.First.ArrivalPlatform != pair.Second.ArrivalPlatform);

	public void StopObservingTracking()
	{
		_tracker.WatchedChanged -= OnWatchedChanged;

		_trackingObservation?.Cancel();
		_trackingObservation?.Dispose();
		_trackingObservation = null;
	}

	/// <summary>Start and destination, split so the header can put the city under the name.</summary>
	public string FromName { get; private set => SetProperty(ref field, value); } = string.Empty;

	public string? FromPlace { get; private set => SetProperty(ref field, value); }

	public string ToName { get; private set => SetProperty(ref field, value); } = string.Empty;

	public string? ToPlace { get; private set => SetProperty(ref field, value); }

	public ObservableCollection<TimelineRow> Rows { get; } = [];

	public JourneyCardModel? Summary { get; private set => SetProperty(ref field, value); }

	/// <summary>The stopovers, and that the journey is put together from several searches.</summary>
	public string? ViaText { get; private set => SetProperty(ref field, value); }

	public string DayText { get; private set => SetProperty(ref field, value); } = string.Empty;

	/// <summary>The journey's own notices as ONE card that folds as a whole (the timeline's rule), or null.</summary>
	public NoticeRow? JourneyNotice
	{
		get;
		private set => SetProperty(ref field, value, [nameof(HasNotices)]);
	}

	public bool HasNotices => JourneyNotice is not null;

	/// <summary>Tickets and prices the provider quotes (empty when it quotes none).</summary>
	public IReadOnlyList<FareRow> Fares
	{
		get;
		private set => SetProperty(ref field, value, [nameof(HasFares), nameof(HasTickets)]);
	} = [];

	public bool HasFares => Fares.Count > 0;

	/// <summary>The section starts collapsed: the preferred ticket is in its header, the rest on demand.</summary>
	public bool FaresExpanded
	{
		get;
		private set => SetProperty(ref field, value,
			[nameof(FaresChevronRotation), nameof(FaresToggleDescription)]);
	}

	public double FaresChevronRotation => FaresExpanded ? 180 : 0;

	public string FaresToggleDescription =>
		FaresExpanded
			? _localization.CurrentStrings.Extras.FaresCollapse
			: _localization.CurrentStrings.Extras.FaresExpand;

	/// <summary>The ticket for the passenger set in the options, named under the section title.</summary>
	public string FaresSummaryName { get; private set => SetProperty(ref field, value); } = string.Empty;

	/// <summary>Its price, shown in the section header.</summary>
	public string FaresSummaryPrice { get; private set => SetProperty(ref field, value); } = string.Empty;

	/// <summary>"Zones: Dresden, Radebeul": the zones are the same for every ticket, so they are said once.</summary>
	public string? FaresZonesText
	{
		get;
		private set => SetProperty(ref field, value, [nameof(HasFaresZones)]);
	}

	public bool HasFaresZones => !string.IsNullOrWhiteSpace(FaresZonesText);

	/// <summary>The conditions the provider prints with its tickets, each once.</summary>
	public string? FaresNotesText
	{
		get;
		private set => SetProperty(ref field, value, [nameof(HasFaresNotes)]);
	}

	public bool HasFaresNotes => !string.IsNullOrWhiteSpace(FaresNotesText);

	/// <summary>
	/// When another ticket pays off, in one line under the passenger's own; null when there is nothing to say.
	/// </summary>
	public string? TicketAdviceText
	{
		get;
		private set => SetProperty(ref field, value, [nameof(HasTicketAdvice), nameof(HasTickets)]);
	}

	/// <summary>Simple mode leaves the ticket arithmetic out (the ticket itself stays).</summary>
	public bool HasTicketAdvice => SimpleMode.Current.Off && !string.IsNullOrEmpty(TicketAdviceText);

	/// <summary>The one ticket card: the passenger's ticket, the advice line, every ticket on demand.</summary>
	public bool HasTickets => HasFares || HasTicketAdvice;

	public Command ToggleFaresCommand { get; }

	public AsyncCommand<FareRow> OpenFareCommand { get; }

	public AsyncCommand<OnDemandRow> OpenBookingCommand { get; }

	public AsyncCommand ShowZonePlanCommand { get; }

	/// <summary>The fare zone plan with the journey's ends marked: where the first ride boards and the last one alights.</summary>
	private Task ShowZonePlanAsync()
	{
		if (_journey is not { } journey) return Task.CompletedTask;

		List<JourneyLeg> rides = [.. journey.Rides];
		Station from = rides.Count > 0 ? rides[0].From : journey.From;
		Station to = rides.Count > 0 ? rides[^1].To : journey.To;

		return Panes.GoToAsync(
			Routes.ZonePlan,
			new ShellNavigationQueryParameters
			{
				[Routes.ZonePlanTarget] =
					new ZonePlanTarget(new ZonePlanStopRef(from.Id, from.Name, from.Place),
						new ZonePlanStopRef(to.Id, to.Name, to.Place))
			},
			this);
	}

	public void ApplyQueryAttributes(IDictionary<string, object> query)
	{
		if (query.TryGetValue(Routes.JourneyData, out object? value) && value is Journey journey)
		{
			if (query.TryGetValue(Routes.Query, out object? asked) && asked is JourneyQuery journeyQuery)
			{
				_query = journeyQuery;
				Bookmark.Refresh();
			}

			_alternativeOf = null;

			Load(journey);
		}
	}

	/// <param name="notBefore">When one can be at the stop at the earliest: later rides that leave before it are passed over.</param>
	private async Task ShowAlternativeAsync(JourneyLeg? leg, bool previous, DateTimeOffset? notBefore = null)
	{
		if (leg is null || _journey is not { } journey || _query is not { } query) return;

		int index = -1;

		for (int i = 0; i < journey.Legs.Count; i++)
		{
			if (ReferenceEquals(journey.Legs[i], leg))
			{
				index = i;

				break;
			}
		}

		if (index < 0) return;

		CancellationTokenSource? earlier = _alternative;

		earlier?.Cancel();

		var cts = new CancellationTokenSource();
		_alternative = cts;

		JourneyStrings strings = _localization.CurrentStrings.Journey;

		AlternativeStatus = strings.LegSearching;

		try
		{
			JourneyResult result =
				await _journeys.GetLegAlternativeAsync(query, journey, index, previous, cts.Token);

			if (cts.IsCancellationRequested || IsDisposed) return;

			if (result.Outcome == JourneyOutcome.Failed)
			{
				DiagnosticLog.Write($"[Leg alternative] failed: {result.ErrorMessage} {result.ErrorDetail}");
			}

			// The one journey that was asked for; a journey that is the same as the one on screen is no answer.
			Journey? next = result.Journeys.Count > 0 ? result.Journeys[0] : null;

			for (int more = 0; more < 3 && next?.Legs.ElementAtOrDefault(index)?.EffectiveDeparture < notBefore; more++)
			{
				result = await _journeys.GetLegAlternativeAsync(query, next, index, previous, cts.Token);

				if (cts.IsCancellationRequested || IsDisposed) return;

				if (result.Journeys.Count == 0) break;

				next = result.Journeys[0];
			}

			// Every try still left too early: that is no answer.
			if (next is null || ReferenceEquals(next, journey) || next.Legs.ElementAtOrDefault(index)?.EffectiveDeparture < notBefore)
			{
				AlternativeStatus = strings.LegNone;

				return;
			}

			_alternativeOf ??= journey;

			Load(next);
			AlternativeStatus = strings.AlternativeShown;
		}
		catch (OperationCanceledException) { }
		catch (Exception ex)
		{
			DiagnosticLog.Write($"Leg alternative failed: {ex}");

			AlternativeStatus = UserError.Text(ex, _settings.ShowTechnicalDetails);
		}
		finally
		{
			// Only the request that is still the current one frees the slot; each one disposes its own source.
			if (ReferenceEquals(_alternative, cts))
			{
				_alternative = null;
			}

			cts.Dispose();
		}
	}

	private async Task ShowLiveAsync(LegRow row)
	{
		if (!row.CanShowLive) return;

		try
		{
			var parameters = new ShellNavigationQueryParameters { [Routes.Line] = row.LineNumber };

			// The leg that was tapped is the run to follow: line, direction and a course with times, from its stops
			// or, when the provider gives no stop positions, from its geometry. Without one the live page would
			// show every vehicle of the line, so a leg that cannot be followed opens nothing.
			if (row.Source is { } leg)
			{
				// The passenger usually looks before the vehicle has reached the boarding stop, so the whole run is
				// looked up (the departure at the boarding stop that is this leg, and its stops before and after).
				// The leg's own course is the fallback.
				AlternativeStatus = _localization.CurrentStrings.Extras.LiveConnecting;

				TrackTarget? target = null;

				try
				{
					target = await _runs.ResolveAsync(leg, row.LineNumber, _settings.TimeoutSeconds);
				}
				catch (Exception ex) when (ex is not OperationCanceledException)
				{
					DiagnosticLog.Write($"Looking up the run of line {row.LineNumber} failed: {ex.Message}");
				}

				// The page was left while the run was looked up: nothing is opened on whatever is in front now.
				if (IsDisposed) return;

				bool fromRun = target is not null;

				target ??= TrackTargets.FromLeg(leg, row.LineNumber);

				AlternativeStatus = string.Empty;

				DiagnosticLog.Write(
					$"[Live] leg {(_journey is { } shown ? shown.Legs.ToList().FindIndex(item => ReferenceEquals(item, leg)) : -1)}: line {row.LineNumber} "
					+ $"{leg.From.Name} {leg.ScheduledDeparture:HH:mm} -> {leg.To.Name}, course from {(fromRun ? "the run of the departure" : "the leg")}: "
					+ $"{(target is { Course.Count: > 0 } ? $"{target.Course[0].Name} -> {target.Course[^1].Name} ({target.Course.Count} points)" : "none")}");

				if (target is not null)
				{
					parameters[Routes.Track] = target;
				}
				else
				{
					DiagnosticLog.Write($"No course to follow for line {row.LineNumber}: {leg.Stops.Count} stops, {leg.Path.Count} path points");

					AlternativeStatus = _localization.CurrentStrings.Extras.TrackNoCourse;

					return;
				}
			}

			// Beside this page as a pane in a wide window (see Panes).
			await Panes.GoToAsync(Routes.Vehicles, parameters, this);
		}
		catch (Exception ex) { DiagnosticLog.Write($"Opening the live page failed: {ex.Message}"); }
	}

	private async Task RefreshAsync()
	{
		if (_journey is not { } current) return;

		IsRefreshing = true;

		try
		{
			// The journey's own rides first; the search is only repeated when one of them cannot be asked.
			Journey? fresh =
				await _refresher.RefreshAsync(current, _settings.TimeoutSeconds) ?? await SearchAgainAsync(current);

			// The page was left, or Earlier/Later replaced the journey meanwhile: this answer is stale.
			if (IsDisposed || !ReferenceEquals(_journey, current)) return;

			if (fresh is null)
			{
				AlternativeStatus = _localization.CurrentStrings.Extras.JourneyRefreshFailed;

				return;
			}

			AlternativeStatus = string.Empty;

			Load(fresh);
		}
		catch (Exception ex) when (ex is not OperationCanceledException)
		{
			// A failed search must say so (the command would only log it and the spinner just stopped).
			DiagnosticLog.Write($"[Journey] refresh failed: {ex.GetType().Name}: {ex.Message}");

			if (!IsDisposed && ReferenceEquals(_journey, current))
			{
				AlternativeStatus = UserError.Text(ex, _settings.ShowTechnicalDetails);
			}
		}
		finally
		{
			IsRefreshing = false;
		}
	}

	/// <summary>
	/// The same connection from a new search that starts a little before it: by its timetable identity, else by its
	/// planned start and end. Null when the provider no longer offers it.
	/// </summary>
	private async Task<Journey?> SearchAgainAsync(Journey current)
	{
		if (_query is not { } query) return null;

		DateTimeOffset? start = JourneyWindow.PlannedStart(current);
		DateTimeOffset? end = JourneyWindow.PlannedEnd(current);
		string key = JourneyWindow.IdentityOf(current);

		JourneyResult result =
			await _journeys.SearchAsync(
				query with
				{
					DateTime = (start ?? query.DateTime) - TimeSpan.FromMinutes(2),
					SearchMode = JourneySearchMode.Departure,
					MaxResults = 6
				});

		return result.Journeys.FirstOrDefault(item => JourneyWindow.IdentityOf(item) == key)
			?? result.Journeys.FirstOrDefault(item => JourneyWindow.PlannedStart(item) == start && JourneyWindow.PlannedEnd(item) == end);
	}

	private async Task ToggleDirectionsAsync(WalkPathRow row)
	{
		row.IsExpanded = !row.IsExpanded;

		if (!row.IsExpanded || row.HasSteps) return;

		IUiStrings strings = _localization.CurrentStrings;

		row.StepsStatus = strings.Common.Loading;

		try
		{
			row.Show(await WayOfAsync(row), StartsAtHouse(row), strings);
		}
		catch (Exception ex)
		{
			DiagnosticLog.Write($"[Walk] directions failed: {ex.GetType().Name}: {ex.Message}");

			row.StepsStatus = UserError.Text(ex, _settings.ShowTechnicalDetails);
		}
	}

	/// <summary>The way of a walk whose ends are on the map (kept for an hour), at the passenger's own pace and without stairs if they avoid them.</summary>
	private Task<WalkPath> WayOfAsync(WalkPathRow row)
	{
		(double latitude, double longitude, double toLatitude, double toLongitude) = EndsOf(row);

		return _directions.GetAsync(latitude, longitude, toLatitude, toLongitude, WayLanguage, _settings.Routing);
	}

	/// <summary>The same way when it was shown before: no request, and nothing changes after the row is on screen.</summary>
	private WalkPath? KeptWayOf(WalkPathRow row)
	{
		(double latitude, double longitude, double toLatitude, double toLongitude) = EndsOf(row);

		return _directions.Kept(latitude, longitude, toLatitude, toLongitude, WayLanguage, _settings.Routing);
	}

	private static (double, double, double, double) EndsOf(WalkPathRow row) =>
		(row.From?.Latitude ?? 0, row.From?.Longitude ?? 0, row.To?.Latitude ?? 0, row.To?.Longitude ?? 0);

	/// <summary>The server words nameless ways ("service road") in German or English only.</summary>
	private string WayLanguage => _localization.LanguageCode.StartsWith("de", StringComparison.OrdinalIgnoreCase) ? "de" : "en";

	private bool StartsAtHouse(WalkPathRow row) =>
		_query?.From.Kind == PlaceKind.Address && _journey?.Origin is { } origin && row.From is { } from && Station.Same(from, origin);

	/// <summary>
	/// A change between two platforms whose walk the provider does not quote: the time there says little without it, so it
	/// is asked for at once. Its chip and the time left change in their own line.
	/// </summary>
	private async Task MeasureWalksAsync(IReadOnlyList<TimelineRow> rows, int build)
	{
		InterchangeRow[] unknown = [.. rows.OfType<InterchangeRow>().Where(row => row is { WalkText: null, HasDirections: true })];

		if (unknown.Length == 0) return;

		await Task.WhenAll(
			unknown.Select(async row =>
			{
				try
				{
					WalkPath path = await WayOfAsync(row);

					if (path.Steps.Count > 0) OnUi(() => row.Show(path, fromHouse: false, _localization.CurrentStrings));
				}
				catch (Exception ex) { DiagnosticLog.Write($"[Walk] a change was not measured: {ex.GetType().Name}: {ex.Message}"); }
			}));

		OnUi(() =>
		{
			if (build == _rowsBuild) ShowRisk(rows);
		});
	}

	/// <summary>The overview says at once that a change is at risk (its row may be far down the page).</summary>
	private void ShowRisk(IReadOnlyList<TimelineRow> rows) =>
		Summary?.HasRisk = rows.Any(row => row is InterchangeRow { HasRisk: true } or WalkRow { HasRisk: true } or WalkPathRow { IsTight: true });

	private async Task OpenWalkMapAsync(WalkPathRow row)
	{
		if (row is not { From: { } from, To: { } to }) return;

		try
		{
			await MapScenes.OpenAsync(MapScenes.FromWalk(await WayOfAsync(row), from, to, row.FromPlatform, row.ToPlatform),
				_localization.CurrentStrings.Journey.Footpath, this);
		}
		catch (Exception ex)
		{
			DiagnosticLog.Write($"[Walk] opening the map failed: {ex.Message}");

			AlternativeStatus = UserError.Text(ex, _settings.ShowTechnicalDetails);
		}
	}

	private async Task OpenMapAsync()
	{
		if (_journey is not { } journey) return;

		try
		{
			ExtrasStrings strings = _localization.CurrentStrings.Extras;

			if (!await MapScenes.OpenAsync(MapScenes.FromJourney(journey), strings.MapJourneyTitle, this))
			{
				AlternativeStatus = strings.MapNoData;
			}
		}
		catch (Exception ex)
		{
			DiagnosticLog.Write($"Opening the map failed: {ex.Message}");

			AlternativeStatus = UserError.Text(ex, _settings.ShowTechnicalDetails);
		}
	}

	private async Task OpenDocumentAsync()
	{
		if (_query is not { } query || _journey is not { } journey) return;

		try
		{
			// The address itself is refused when opened in a browser (HTTP 403); the app fetches the PDF
			// and hands the file to the system viewer.
			JourneyDocument? document = await _journeys.GetJourneyDocumentAsync(query, journey);

			if (document is null)
			{
				AlternativeStatus = _localization.CurrentStrings.Extras.PdfFailed;

				return;
			}

			string path = System.IO.Path.Combine(FileSystem.CacheDirectory, document.FileName);

			await File.WriteAllBytesAsync(path, document.Content);

			await FileSharing.OpenPdfAsync(path, document.FileName);
		}
		catch (Exception ex)
		{
			DiagnosticLog.Write($"Opening the journey document failed: {ex.Message}");

			AlternativeStatus = UserError.Text(ex, _settings.ShowTechnicalDetails);
		}
	}

	private TimelineOptions? _builtOptions;

	private TimelineOptions CurrentOptions() =>
		new(
			_settings.ShowWalkingLegs,
			_settings.ExpandNotices,
			_settings.ShowTechnicalDetails,
			_settings.ShowOccupancy,
			_settings.ShowPlatforms,
			_settings.ExpandStops,

			// The walk pace the routing preferences carry, so a change can say "tight at your pace".
			_settings.Routing.Pace);

	/// <summary>Rebuilds the timeline if a display setting changed since it was built.</summary>
	public void RefreshFromSettings()
	{
		OnPropertyChanged(nameof(ExpertViewEnabled));

		if (_journey is not null && _builtOptions != CurrentOptions())
		{
			RefreshLocalizedDisplay();
		}
	}

	private void Load(Journey journey)
	{
		if (ReferenceEquals(_journey, journey)) return;

		try
		{
			_journey = journey;
			_askedAt = Environment.TickCount64;
			_answeredAt = DateTimeOffset.UtcNow;
			_saysAge = false;
			UpdateFollowState();

			Notify(nameof(IsHandOffAvailable), nameof(HasLegAlternatives), nameof(HasDocument));

			RefreshActions();

			LoadError = null;

			BuildLocalizedDisplay(journey);
		}
		catch (Exception ex)
		{
			DiagnosticLog.Write($"Journey display failed:\n{ex}");

			LoadError = _localization.CurrentStrings.Journey.CouldNotBeDisplayed;
		}
	}

	private void OnSimpleModeChanged(object? sender, EventArgs e)
	{
		Summary?.Simple = SimpleMode.Current.IsOn;
		Notify(nameof(HasTicketAdvice), nameof(HasTickets));
	}

	private void BuildLocalizedDisplay(Journey journey)
	{
		Summary =
			new JourneyCardModel(journey)
			{
				Passenger = _settings.Passenger,
				// The page header already names start and destination: the card does not repeat them.
				ShowEndpoints = false,
				MapCommand = OpenMapCommand,
				Actions = Actions
			};

		Station start = journey.Origin ?? journey.From;

		Station end = journey.Destination ?? journey.To;

		FromName = start.Name;

		FromPlace = StopLabel.PlaceFor(start.Name, start.Place);

		ToName = end.Name;

		ToPlace = StopLabel.PlaceFor(end.Name, end.Place);

		DayText =
			journey.Departure is { } departure
				? Format.DayLabel(Format.ToWall(departure))
				: string.Empty;

		ViaText = StopoverText.Header(_query, journey.Parts is not null);

		// Journey-level notices that a leg or transfer already
		// carries would otherwise show twice.
		var nested =
			journey.Legs.SelectMany(l => l.Notices)
				.Concat(journey.Transfers.SelectMany(t => t.Notices)).ToHashSet();

		var options = CurrentOptions();

		_builtOptions = options;

		BuildFares(journey);

		_ = BorrowFaresAsync(journey);

		List<string> notices =
			[.. journey.Notices.Where(n => !string.IsNullOrWhiteSpace(n) && !nested.Contains(n)).Distinct()
				.Select(n => WordNotice(n, options.Technical))];

		JourneyNotice =
			notices.Count == 0 ? null : new NoticeRow
			{
				Text = notices[0],
				Texts = notices.Count > 1 ? notices : null,
				Description = string.Join(" ", notices),
				Expanded = options.ExpandNotices,
				Technical = options.Technical
			};

		// The first display builds only what a screen shows; the rows below it follow once the page says it is drawn (every
		// row is a rich template, and building all of them stood between the tap and the page). A rebuild shows all at once.
		bool first = Rows.Count == 0;
		int build = ++_rowsBuild;
		List<TimelineRow> rows =
			[.. TimelineRowFactory.Build(journey, options, _query is { } asked ? ViaRouting.Normalize(asked).Stopovers : null)];

		KeepUnfolded(rows);
		ShowRisk(rows);

		foreach (TimelineRow row in rows)
		{
			if (row is LegRow leg)
			{
				leg.CanSwapRide = HasLegAlternatives;
				leg.Owner = this;
			}
			else if (row is OnDemandRow onDemand)
			{
				onDemand.Owner = this;
			}
			else if (row is WalkPathRow walk)
			{
				walk.CanSwapRide = HasLegAlternatives;
				walk.Owner = this;
			}
		}

		int now = first && rows.Count > FirstRows ? FirstRows : rows.Count;

		CollectionSync.Show(Rows, now < rows.Count ? rows[..now] : rows);

		_rest = rows[now..];

		if (_drawn && _rest.Count > 0) _ = ShowRestSoonAsync();

		_ = MeasureWalksAsync(rows, build);

		LoadError = null;
	}

	/// <summary>
	/// A refreshed journey stays as the passenger left it: unfolded stops and ways are unfolded again, a measured walk is
	/// known from the start.
	/// </summary>
	private void KeepUnfolded(List<TimelineRow> rows)
	{
		Dictionary<string, bool> was = [];

		foreach (TimelineRow row in Rows)
		{
			if (row is LegRow ride) was[KeyOf(ride)] = ride.IsExpanded;
			else if (row is WalkPathRow walk) was[KeyOf(walk)] = walk.IsExpanded;
		}

		for (int i = rows.Count - 1; i >= 0; i--)
		{
			if (rows[i] is LegRow ride && was.TryGetValue(KeyOf(ride), out bool open) && open != ride.IsExpanded)
			{
				Unfold(rows, i, ride);
			}
			else if (rows[i] is WalkPathRow { HasDirections: true } walk && was.TryGetValue(KeyOf(walk), out open)
				&& (open || walk is InterchangeRow { WalkText: null }) && KeptWayOf(walk) is { } way)
			{
				walk.Show(way, StartsAtHouse(walk), _localization.CurrentStrings);
				walk.IsExpanded = open;
			}
		}
	}

	private static string KeyOf(LegRow ride) => $"{ride.LineText}|{ride.Source?.From.Id ?? ride.Source?.From.Name}";

	private static string KeyOf(WalkPathRow walk) => $"{walk.From?.Id ?? walk.From?.Name}|{walk.To?.Id ?? walk.To?.Name}";

	/// <summary>The rows a phone screen shows under the overview card.</summary>
	private const int FirstRows = 4;

	private int _rowsBuild;

	/// <summary>The rows that wait for the page to be drawn.</summary>
	private List<TimelineRow> _rest = [];

	private bool _drawn;

	/// <summary>The page stands on screen: the rows below the first ones may follow.</summary>
	public void ShowRest()
	{
		_drawn = true;

		foreach (TimelineRow row in _rest) Rows.Add(row);

		_rest = [];
	}

	/// <summary>For a journey that came after its page.</summary>
	private async Task ShowRestSoonAsync()
	{
		await Task.Delay(48);
		OnUi(ShowRest);
	}

	/// <summary>
	/// One notice the app added itself while planning, in the user's language. The core library carries only
	/// a stable marker (it has no strings); the technical view shows the marker as it is.
	/// </summary>
	private static string WordNotice(string notice, bool technical) =>
		!technical
		&& string.Equals(notice, BikeFeeder.UnavailableNotice, StringComparison.Ordinal)
			? LocalizationService.Current.CurrentStrings.Journey.BikeFeederHint
		: notice;

	private void RefreshLocalizedDisplay()
	{
		if (_journey is null) return;

		try
		{
			BuildLocalizedDisplay(_journey);
		}
		catch (Exception ex)
		{
			DiagnosticLog.Write($"Localized journey refresh failed:\n{ex}");

			LoadError = _localization.CurrentStrings.Journey.CouldNotBeDisplayed;
		}
	}

	/// <summary>Puts the stops of the ride at <paramref name="at"/> under its row, or takes exactly those away again.</summary>
	private static void Unfold(IList<TimelineRow> rows, int at, LegRow leg)
	{
		for (int i = 0; i < leg.Intermediates.Count; i++)
		{
			if (!leg.IsExpanded) rows.Insert(at + 1 + i, leg.Intermediates[i]);
			else if (at + 1 < rows.Count && rows[at + 1] is IntermediateRow) rows.RemoveAt(at + 1);
		}

		leg.IsExpanded = !leg.IsExpanded;
	}

	private void ToggleStops(LegRow? leg)
	{
		try
		{
			if (leg is { HasIntermediates: true } && Rows.IndexOf(leg) is >= 0 and int at) Unfold(Rows, at, leg);
		}
		catch (Exception ex) { DiagnosticLog.Write($"Toggle stops failed:\n{ex}"); }
	}

	/// <summary>
	/// Asks how to share; answers the chosen format's own text, or null. Set by the page.
	/// </summary>
	public Func<JourneyStrings, Task<string?>>? ChooseShareFormat { get; set; }

	/// <summary>Text for messengers, or a rendered picture of the journey.</summary>
	private async Task ShareAsync()
	{
		if (_journey is null) return;

		IUiStrings strings = _localization.CurrentStrings;
		JourneyStrings text = strings.Journey;

		try
		{
			JourneyShareModel model = JourneyShareModel.Create(_journey, strings, _settings.Passenger);

			string? choice = ChooseShareFormat is null ? text.ShareAsText : await ChooseShareFormat(text);

			if (choice == text.ShareAsImage)
			{
				string path = await JourneyShareImage.RenderToFileAsync(model, strings);

				await FileSharing.ShareAsync(path, "image/png", text.ShareTitle);
			}
			else if (choice == text.ShareAsCalendar)
			{
				string? file = JourneyCalendar.Build(_journey, $"{model.Origin} \u2192 {model.Destination}",
					JourneyShareText.Build(model, strings), _settings.DefaultLeadMinutes,
					DateTimeOffset.UtcNow);

				if (file is null)
				{
					AlternativeStatus = text.CalendarUnavailable;

					return;
				}

				string path = Path.Combine(FileSystem.CacheDirectory, "journey.ics");

				await File.WriteAllTextAsync(path, file, new System.Text.UTF8Encoding(false));

				await FileSharing.ShareAsync(path, JourneyCalendar.MediaType, text.ShareAsCalendar);
			}
			else if (choice == text.ShareAsText)
			{
				await FileSharing.ShareTextAsync(JourneyShareText.Build(model, strings), text.ShareTitle);
			}
		}
		catch (Exception ex)
		{
			DiagnosticLog.Write($"Share failed:\n{ex}");
			AlternativeStatus = UserError.Text(ex, _settings.ShowTechnicalDetails);
		}
	}
}
