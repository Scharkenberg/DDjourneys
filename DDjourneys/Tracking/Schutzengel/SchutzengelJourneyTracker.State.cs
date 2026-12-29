using DDjourneys.Core.Diagnostics;
using System.Globalization;
using System.Text.Json;
using DDjourneys.Core.Models;
using DDjourneys.Core.Providers.Abstractions;
using DDjourneys.Core.Providers;
using DDjourneys.Core.Providers.Vvo;
using DDjourneys.Core.Tracking;
using DDjourneys.Core.Services;
using DDjourneys.Core.Storage;
using DDjourneys.Core.Tracking.Live;
using DDjourneys.Localization;
using DDjourneys.Support;

namespace DDjourneys.Tracking.Schutzengel;

internal sealed partial class SchutzengelJourneyTracker
{
	// ----- Derived state -----

	/// <summary>Recomputes every entry from the cache and the clock and collects what has to happen.</summary>
	private PendingEffects Recompute()
	{
		DateTimeOffset now = Now;
		TrackingStrings strings = LocalizationService.Current.CurrentStrings.Tracking;

		var effects = new PendingEffects();
		List<WatchedJourney> views = [with(capacity: _entries.Count)];

		// Journeys that may own the live presentation: under way first, then those about to start,
		// each by departure. The first one is the automatic choice.
		List<(WatchEntry Entry, WatchedJourney View)> underway = [];
		List<WatchedJourney> upcoming = [];
		bool run = false;

		// The reference client lists a plan only while no other plan replaces it (trip_reference); finished
		// plans always stay in the history.
		// A plan counts as replaced only by ANOTHER plan that names its trip, never by itself.
		Dictionary<string, List<string>> replacedBy = [with(StringComparer.Ordinal)];

		foreach (WatchEntry candidate in _entries.Values)
		{
			if (candidate.Info.TripReference is { Length: > 0 } reference)
			{
				if (!replacedBy.TryGetValue(reference, out List<string>? owners))
				{
					replacedBy[reference] = owners = [];
				}

				owners.Add(candidate.Info.PlanId);
			}
		}

		foreach (WatchEntry entry in _entries.Values)
		{
			if (entry.Status != WatchStatus.Recent
				&& entry.Info.ActiveTripId is { } tripId
				&& replacedBy.TryGetValue(tripId, out List<string>? replacers)
				&& replacers.Any(owner => !string.Equals(owner, entry.Info.PlanId, StringComparison.Ordinal)))
			{
				continue;
			}

			WatchedJourney view = Evaluate(entry, now, strings, effects);

			views.Add(view);

			if (view.Status == WatchStatus.Active && view.Phase != TrackingPhase.Paused)
			{
				run = true;
				underway.Add((entry, view));
			}
			else if (view.Status == WatchStatus.Planned
				&& view.Departure is { } departure
				&& departure > now
				&& departure - entry.Info.Options.StartLead - MonitorWindow <= now)
			{
				run = true;
				upcoming.Add(view);
			}
		}

		underway.Sort((left, right) => Before(left.View.Departure, right.View.Departure) ? -1 : Before(right.View.Departure, left.View.Departure) ? 1 : 0);
		upcoming.Sort((left, right) => Before(left.Departure, right.Departure) ? -1 : Before(right.Departure, left.Departure) ? 1 : 0);

		_calmUntil =
			underway.Count == 0 && upcoming.Count > 0 && upcoming[0].Departure is { } next
				? next - CalmMargin
				: DateTimeOffset.MinValue;

		_underWay = underway.Count > 0;
		_atRisk = underway.Any(item => item.View.Phase == TrackingPhase.AtRisk);
		FindMoments(underway.Select(item => item.Entry).Concat(upcoming.Select(view => _entries[view.PlanId])), now);

		string? chosen =
			LivePlanSelector.Choose(
				_preferredLive,
				(List<string>)[.. underway.Select(item => item.View.PlanId).Concat(upcoming.Select(item => item.PlanId))]);

		WatchEntry? focus = null;
		WatchedJourney? focusView = null;
		WatchedJourney? waiting = null;

		foreach ((WatchEntry entry, WatchedJourney view) in underway)
		{
			if (view.PlanId == chosen)
			{
				focus = entry;
				focusView = view;
			}
		}

		if (focus is null)
		{
			waiting = upcoming.FirstOrDefault(view => view.PlanId == chosen);
		}

		views.Sort(CompareViews);

		PlanAlerts(views, now, strings, effects);

		_timelines =
			_entries.Where(item => item.Value.Timeline is not null)
				.ToDictionary(item => item.Key, item => item.Value.Timeline!, StringComparer.Ordinal);

		effects.ShouldRun = run;
		effects.Forgotten = [.. _pendingForgotten];
		_pendingForgotten.Clear();

		if (!SameWatchlist(_watched, views))
		{
			_watched = views;
			effects.WatchlistChanged = true;
		}

		string? previousLive = _livePlanId;

		ScheduleLiveNotification(focus, focusView, waiting, ChoosePaused(views, focus, waiting, run, now), run, now, strings, effects);

		if (!string.Equals(previousLive, _livePlanId, StringComparison.Ordinal))
		{
			effects.WatchlistChanged = true;
		}

		return effects;
	}

	/// <summary>The last moment behind and the first one ahead at which something shown or alerted changes by the clock alone.</summary>
	private void FindMoments(IEnumerable<WatchEntry> entries, DateTimeOffset now)
	{
		TimeSpan getOff = TimeSpan.FromMinutes(GetOffAlarm.Lead(_getOffLeadMinutes?.Invoke() ?? GetOffAlarm.DefaultLead));

		_lastMoment = DateTimeOffset.MinValue;
		_nextMoment = DateTimeOffset.MaxValue;

		void Add(DateTimeOffset? at)
		{
			if (at is not { } moment) return;

			if (moment >= now)
			{
				if (moment < _nextMoment) _nextMoment = moment;
			}
			else if (moment > _lastMoment) _lastMoment = moment;
		}

		foreach (WatchEntry entry in entries)
		{
			DateTimeOffset? start = entry.Timeline?.Start ?? entry.Summary?.Departure;

			Add(start);
			Add(start - entry.Info.Options.StartLead);
			Add(entry.Timeline?.End ?? entry.Summary?.Arrival);

			if (entry.Timeline is not { } timeline) continue;

			foreach (TripEpisode episode in timeline.Episodes)
			{
				Add(episode.From.Effective);
				Add(episode.To.Effective);

				if (!episode.IsIndividual) Add(episode.To.Effective - getOff);
			}
		}
	}

	private const int UnconfirmedArrivalGraceMinutes = 30;

	/// <summary>
	/// A connection-risk notice about a change the provider ensures. The guarantee is authoritative (the next vehicle
	/// waits); the service's notice only sees the clock. Such a notice is neither shown nor alerted.
	/// </summary>
	private static bool IsOutrankedByGuarantee(WatchEntry entry, SchutzengelNotice notice)
	{
		if (notice.Severity != SchutzengelNoticeSeverity.ConnectionRisk) return false;

		if (entry.Timeline?.CoversEnsuredChange(notice.Text) == true) return true;

		// Before the timeline is loaded, the summary alone decides: every change of the trip is ensured.
		return entry.Summary?.EnsuredChanges is { Count: > 0 } changes && changes.All(flag => flag);
	}

	/// <summary>
	/// A boarding instruction is obsolete once the ride it is about is under way: it was issued before that ride's
	/// planned departure and the passenger has since boarded (the current ride started after the notice).
	/// </summary>
	private static bool IsBoardingDone(WatchEntry entry, SchutzengelNotice notice, TripSnapshot snapshot)
	{
		if (!notice.IsBoardingInstruction
			|| snapshot.Stage != TripStage.Riding
			|| notice.Time is not { } issued
			|| entry.Timeline is not { } timeline
			|| snapshot.EpisodeIndex < 0
			|| snapshot.EpisodeIndex >= timeline.Episodes.Count)
		{
			return false;
		}

		return timeline.Episodes[snapshot.EpisodeIndex].From.Scheduled is { } rideStart
			&& issued <= rideStart;
	}

	private static string NoticeKey(SchutzengelNotice notice) =>
		string.Create(CultureInfo.InvariantCulture, $"{notice.Time?.ToUnixTimeMilliseconds()}|{notice.Text}");

	private const string DismissedNoticePrefix = "tracking.dismissed_notice.";

	private string? DismissedNoticeKey(string planId)
	{
		if (_dismissedNotices.TryGetValue(planId, out string? key)) return key;

		try
		{
			string stored = Preferences.Default.Get(DismissedNoticePrefix + planId, string.Empty);

			if (stored.Length > 0)
			{
				_dismissedNotices[planId] = stored;

				return stored;
			}
		}
		catch (Exception ex)
		{
			DiagnosticLog.Write($"[SCHUTZENGEL] Dismissed notice unreadable: {ex.Message}");
		}

		return null;
	}

	public Task DismissNoticeAsync(string planId, CancellationToken cancellationToken = default)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(planId);

		return RunAsync(
			() =>
			{
				if (_entries.TryGetValue(planId, out WatchEntry? entry) && entry.Notices.Count > 0)
				{
					string key = NoticeKey(entry.Notices[^1]);

					_dismissedNotices[planId] = key;

					try
					{
						Preferences.Default.Set(DismissedNoticePrefix + planId, key);
					}
					catch (Exception ex)
					{
						DiagnosticLog.Write($"[SCHUTZENGEL] Dismissed notice not saved: {ex.Message}");
					}
				}

				return Task.FromResult(Recompute());
			},
			cancellationToken);
	}

	private static TripWalks? ToTripWalks(FollowedWalk? walk) =>
		walk is { IsEmpty: false }
			? new TripWalks(walk.LeadSeconds, walk.From, walk.FromLatitude, walk.FromLongitude,
				walk.TrailSeconds, walk.To, walk.ToLatitude, walk.ToLongitude)
			: null;

	private WatchedJourney Evaluate(WatchEntry entry, DateTimeOffset now, TrackingStrings strings,
		PendingEffects effects)
	{
		SchutzengelPlanInfo info = entry.Info;

		// The service follows vehicles only: the walks to the first stop and from the last one are added here.
		if (!entry.WalksLoaded)
		{
			entry.WalksLoaded = true;
			entry.Walks = ToTripWalks(FollowedWalks.Load(info.PlanId));
		}

		entry.Timeline?.SetWalks(entry.Walks);

		TripSnapshot snapshot = entry.Timeline?.Calculate(now) ?? TripSnapshot.Empty;
		SchutzengelNotice? newest = entry.Notices.Count > 0 ? entry.Notices[^1] : null;

		// An ensured change cannot be at risk: the provider's guarantee outranks the service's clock-based notice.
		if (newest is not null && IsOutrankedByGuarantee(entry, newest))
		{
			newest = null;
		}

		// Swiped away by the user: gone until a newer notice arrives.
		if (newest is not null && DismissedNoticeKey(info.PlanId) == NoticeKey(newest))
		{
			newest = null;
		}

		DateTimeOffset? start = entry.Timeline?.Start ?? entry.Summary?.Departure;
		DateTimeOffset? end = entry.Timeline?.End ?? entry.Summary?.Arrival;

		bool periodic = info.Options.IsPeriodic;

		WatchStatus status;
		bool waitsForNext = false;

		if (info.Deactivated)
		{
			status = WatchStatus.Deactivated;
		}
		else if (end is { } finish && finish < now && !periodic
			&& (entry.Timeline is not null || finish.AddMinutes(UnconfirmedArrivalGraceMinutes) < now))
		{
			// Without live data the planned arrival is only a guess: a delayed journey is not over yet.
			status = WatchStatus.Recent;
		}
		else if (end is { } over && over < now && periodic)
		{
			// A periodic plan waits for its next trip instead of completing.
			status = WatchStatus.Planned;
			waitsForNext = true;
		}
		else if (start is { } begin && begin - info.Options.StartLead <= now)
		{
			status = WatchStatus.Active;
		}
		else
		{
			status = WatchStatus.Planned;
		}

		// Only the newest notice counts, and only while it is still relevant (see NoticePolicy);
		// this runs on every render pass, so an outdated notice disappears within seconds.
		bool journeyOver = status is WatchStatus.Recent or WatchStatus.Deactivated;

		SchutzengelNotice? latest =
			newest is not null
			&& NoticePolicy.Evaluate(
				newest.Severity switch
				{
					SchutzengelNoticeSeverity.Cancellation => NoticeKind.Cancellation,
					SchutzengelNoticeSeverity.ConnectionRisk => NoticeKind.ConnectionRisk,
					_ => newest.IsBoardingInstruction ? NoticeKind.Instruction : NoticeKind.Information
				},
				newest.Time,
				journeyOver,
				snapshot.Risk is not null,
				now).IsVisible && !IsBoardingDone(entry, newest, snapshot) ? newest : null;

		bool freshRisk = latest is { Severity: SchutzengelNoticeSeverity.ConnectionRisk };

		TrackingPhase phase;

		if (status == WatchStatus.Deactivated)
		{
			phase = TrackingPhase.Paused;
		}
		else if (newest?.Severity == SchutzengelNoticeSeverity.Cancellation)
		{
			phase = TrackingPhase.Cancelled;
		}
		else if (snapshot.Risk is { Missed: true })
		{
			// Also when the time of arrival has passed: nobody arrived with a vehicle they missed.
			phase = TrackingPhase.AtRisk;
		}
		else if (status == WatchStatus.Recent || waitsForNext)
		{
			phase = TrackingPhase.Arrived;
		}
		else if (snapshot.Risk is not null || freshRisk)
		{
			phase = TrackingPhase.AtRisk;
		}
		else
		{
			phase = status == WatchStatus.Active ? snapshot.Phase : TrackingPhase.Planned;
		}

		entry.Status = status;
		entry.Phase = phase;
		entry.Snapshot = snapshot;

		RaiseTransitions(entry, status, phase, snapshot, latest, start, now, strings, effects);

		entry.LastStatus = status;
		entry.LastPhase = phase;
		entry.LastEpisode = snapshot.EpisodeIndex;
		entry.Seen = true;

		bool riding = status == WatchStatus.Active && snapshot.Stage != TripStage.NotStarted;

		return new WatchedJourney(
			info.PlanId,
			entry.Summary?.Fingerprint,
			entry.Summary?.Origin ?? snapshot.Origin ?? string.Empty,
			entry.Summary?.Destination ?? snapshot.Destination ?? string.Empty,
			start,
			end,
			entry.Summary?.Lines ?? [],
			status,
			phase,
			riding || status == WatchStatus.Recent ? snapshot.Progress : 0,
			snapshot.Stage == TripStage.Riding && status == WatchStatus.Active ? snapshot.MotName : null,
			riding ? snapshot.NextStop : null,
			riding ? snapshot.NextStopTime : null,
			latest?.Text,
			info.Options.ToWatchOptions(),
			periodic,
			entry.Summary?.EnsuredChanges,
			(List<WatchedNotice>)
			[.. entry.Notices.OrderByDescending(item => item.Time ?? DateTimeOffset.MinValue)
				.Select(item => new WatchedNotice(item.Time, item.Text, item.Severity != SchutzengelNoticeSeverity.Information))]);
	}

	private void RaiseTransitions(WatchEntry entry, WatchStatus status, TrackingPhase phase,
		TripSnapshot snapshot, SchutzengelNotice? latest, DateTimeOffset? start, DateTimeOffset now,
		TrackingStrings strings, PendingEffects effects)
	{
		string planId = entry.Info.PlanId;
		SchutzengelOptions options = entry.Info.Options;
		bool alertable = status is WatchStatus.Planned or WatchStatus.Active;
		bool problemAlerted = false;

		LiveJourneyState State(string? message) => new(planId, phase, snapshot.LegIndex, snapshot.LegCount,
			snapshot.PlannedArrival, snapshot.Arrival, message, now);

		// On the way: "time to go" is over, and in the next ride so is getting off the one before.
		if (status == WatchStatus.Active && snapshot.Stage != TripStage.NotStarted && !entry.StartAlertCleared)
		{
			entry.StartAlertCleared = true;
			effects.Actions.Add(() => _surface.ClearAlert(planId, JourneyAlertKind.Start));
		}

		if (snapshot.Stage == TripStage.Riding && entry.GetOffAlertedEpisode is >= 0 and int rung && rung < snapshot.EpisodeIndex)
		{
			entry.GetOffAlertedEpisode = -1;
			effects.Actions.Add(() => _surface.ClearAlert(planId, JourneyAlertKind.GetOff));
		}

		// New notices since the last look. The first load only seeds the counter.
		if (entry.NoticesLoaded)
		{
			if (!entry.NoticesSeeded)
			{
				entry.AlertedNotices = entry.Notices.Count;
				entry.NoticesSeeded = true;
			}
			else
			{
				foreach (SchutzengelNotice notice in entry.Notices.Skip(entry.AlertedNotices))
				{
					if (IsOutrankedByGuarantee(entry, notice)) continue;

					bool problem = notice.Severity != SchutzengelNoticeSeverity.Information;

					if (!alertable || !(problem ? options.Problem : options.Change)) continue;

					problemAlerted |= problem;

					effects.Actions.Add(
						() => _surface.ShowAlert(
							new JourneyAlert(
							planId,
							problem ? JourneyAlertKind.Problem : JourneyAlertKind.Change,
							problem ? strings.NotifProblemAlertTitle : strings.NotifChangeAlertTitle,
							notice.Text,
							// The service's "change" notices announce exits and changes; the get-off alarm is the one
							// with a sound, these arrive quietly. Problems keep the alert channel.
							Gentle: !problem)));
				}

				entry.AlertedNotices = entry.Notices.Count;
			}
		}

		if (!entry.Seen)
		{
			entry.JoinedLate = status == WatchStatus.Active && start > now;

			return;
		}

		if (entry.LastStatus == WatchStatus.Planned && status == WatchStatus.Active)
		{
			if (options.StartActive && !IsStartAlertGiven(entry, now))
			{
				JourneyAlert alert = SchutzengelLiveContent.StartAlert(planId, snapshot, entry.Summary, start, strings);

				KeepStartAlert(entry, now);
				effects.Actions.Add(() => _surface.ShowAlert(alert));
			}

			effects.Events.Add(new JourneyTrackingEvent(JourneyTrackingEventKind.Started, State(null)));
		}
		else if (status == WatchStatus.Active
			&& phase == entry.LastPhase
			&& snapshot.EpisodeIndex != entry.LastEpisode)
		{
			effects.Events.Add(new JourneyTrackingEvent(JourneyTrackingEventKind.Updated, State(null)));
		}

		// B5: the get-off alarm. Once per ride, at the lead time the settings say - it rides the render
		// pass like every other presentation decision, so it never adds a fetch of its own.
		if (alertable
			&& status == WatchStatus.Active
			&& snapshot.Stage == TripStage.Riding
			&& snapshot.EpisodeEnd is { Name.Length: > 0 } end
			&& GetOffAlarm.Due(end.Effective,
				GetOffAlarm.Lead(_getOffLeadMinutes?.Invoke() ?? GetOffAlarm.DefaultLead),
				now) && entry.GetOffAlertedEpisode != snapshot.EpisodeIndex)
		{
			entry.GetOffAlertedEpisode = snapshot.EpisodeIndex;

			string alighting = SchutzengelLiveContent.GetOffText(entry.Timeline?.Episodes ?? [], snapshot.EpisodeIndex, end, strings);

			bool gentle = _getOffAlarmSound is { } sound ? !sound() : false;

			effects.Actions.Add(
				() => _surface.ShowAlert(
					new JourneyAlert(planId, JourneyAlertKind.GetOff, strings.NotifGetOffAlertTitle,
						alighting, gentle)));
		}

		if (phase == entry.LastPhase) return;

		switch (phase)
		{
			case TrackingPhase.AtRisk when alertable:
				{
					string text =
						snapshot.Risk is { } risk
							? string.Format(CultureInfo.CurrentCulture,
								risk.Missed ? strings.NotifMissedText : strings.NotifTightText, risk.Station)
							: latest?.Text ?? string.Empty;

					if (options.Problem && !problemAlerted)
					{
						effects.Actions.Add(
							() => _surface.ShowAlert(
								new JourneyAlert(planId, JourneyAlertKind.Problem, strings.PhaseAtRisk,
									text)));
					}

					effects.Events.Add(new JourneyTrackingEvent(JourneyTrackingEventKind.RiskChanged, State(text)));
					break;
				}

			case TrackingPhase.Cancelled:
				effects.Events.Add(
					new JourneyTrackingEvent(JourneyTrackingEventKind.Cancelled, State(latest?.Text)));
				break;

			case TrackingPhase.Arrived when entry.LastStatus == WatchStatus.Active:
			{
				string destination = snapshot.Destination ?? entry.Summary?.Destination ?? string.Empty;

				effects.Actions.Add(
					() => _surface.ShowAlert(
						new JourneyAlert(planId, JourneyAlertKind.Arrived, strings.NotifArrivedTitle,
							destination)));

				effects.Events.Add(new JourneyTrackingEvent(JourneyTrackingEventKind.Arrived, State(destination)));
				break;
			}

			case TrackingPhase.InProgress or TrackingPhase.AtInterchange
				when entry.LastPhase is TrackingPhase.AtRisk:
				effects.Events.Add(new JourneyTrackingEvent(JourneyTrackingEventKind.RiskChanged, State(null)));
				break;
		}
	}

	private const string StartAlertPrefix = "tracking.start_alert.";

	/// <summary>
	/// The start alert comes once per trip. Its moment is kept on the device, because the system may raise it while the app
	/// is suspended or has ended: the app then woke, saw the journey start and said it again, and so did a later delay.
	/// </summary>
	private static bool IsStartAlertGiven(WatchEntry entry, DateTimeOffset now)
	{
		if (!entry.StartAlertLoaded)
		{
			entry.StartAlertLoaded = true;
			entry.StartAlertAt = null;

			try
			{
				string[] stored = Preferences.Default.Get(StartAlertPrefix + entry.Info.PlanId, string.Empty).Split('|');

				if (stored is [var trip, var at] && trip == (entry.Info.ActiveTripId ?? string.Empty)
					&& long.TryParse(at, NumberStyles.None, CultureInfo.InvariantCulture, out long seconds))
				{
					entry.StartAlertAt = DateTimeOffset.FromUnixTimeSeconds(seconds);
				}
			}
			catch (Exception ex) { DiagnosticLog.Write($"[SCHUTZENGEL] Start alert unreadable: {ex.Message}"); }
		}

		return entry.StartAlertAt <= now;
	}

	/// <summary>Keeps when the start alert is due or was given; null: none is planned any more.</summary>
	private static void KeepStartAlert(WatchEntry entry, DateTimeOffset? at)
	{
		if (entry.StartAlertAt == at) return;

		entry.StartAlertAt = at;

		try
		{
			string key = StartAlertPrefix + entry.Info.PlanId;

			if (at is { } moment)
			{
				Preferences.Default.Set(key, string.Create(CultureInfo.InvariantCulture, $"{entry.Info.ActiveTripId}|{moment.ToUnixTimeSeconds()}"));
			}
			else
			{
				Preferences.Default.Remove(key);
			}
		}
		catch (Exception ex) { DiagnosticLog.Write($"[SCHUTZENGEL] Start alert not kept: {ex.Message}"); }
	}

	private string _plannedKey = string.Empty;

	private static readonly TimeSpan LateStartLead = TimeSpan.FromMinutes(1);

	/// <summary>
	/// The start and get-off alerts still to come, for a surface that hands them to the system: the same rules as in
	/// <see cref="RaiseTransitions"/>, ahead of time.
	/// </summary>
	private void PlanAlerts(List<WatchedJourney> views, DateTimeOffset now, TrackingStrings strings, PendingEffects effects)
	{
		// Before the first list nothing is known, and "none" would call off what an earlier run planned.
		if (!_surface.PlansAlerts || _planListSyncedAt == DateTimeOffset.MinValue) return;

		int lead = GetOffAlarm.Lead(_getOffLeadMinutes?.Invoke() ?? GetOffAlarm.DefaultLead);
		bool gentle = _getOffAlarmSound is { } sound && !sound();
		List<PlannedAlert> planned = [];
		HashSet<WatchEntry> starting = [];

		void Add(JourneyAlert alert, int part, DateTimeOffset at)
		{
			if (at > now) planned.Add(new PlannedAlert(alert, part, at - _serverOffset));
		}

		foreach (WatchedJourney view in views)
		{
			if (view.Status is not (WatchStatus.Planned or WatchStatus.Active)
				|| view.Phase == TrackingPhase.Cancelled
				|| !_entries.TryGetValue(view.PlanId, out WatchEntry? entry))
			{
				continue;
			}

			if (entry.Info.Options.StartActive && view.Departure is { } departure && !IsStartAlertGiven(entry, now)
				&& departure - (entry.JoinedLate ? LateStartLead : entry.Info.Options.StartLead) is var due && due > now)
			{
				Add(SchutzengelLiveContent.StartAlert(view.PlanId, entry.Snapshot, entry.Summary, departure, strings), 0, due);
				KeepStartAlert(entry, due);
				starting.Add(entry);
			}

			if (lead <= 0 || entry.Timeline is not { } timeline) continue;

			for (int i = 0; i <= timeline.LastReached; i++)
			{
				// Once per ride: a delay that grows after the alarm does not ring it again.
				if (i == entry.GetOffAlertedEpisode) continue;

				if (timeline.Episodes[i] is not { IsIndividual: false, To: { Name.Length: > 0, Effective: { } arrival } end }) continue;

				Add(new JourneyAlert(view.PlanId, JourneyAlertKind.GetOff, strings.NotifGetOffAlertTitle,
						SchutzengelLiveContent.GetOffText(timeline.Episodes, i, end, strings), gentle),
					i, arrival - TimeSpan.FromMinutes(lead));
			}
		}

		// Paused, switched off or cancelled before it was due: it was not given.
		foreach (WatchEntry entry in _entries.Values)
		{
			if (!starting.Contains(entry) && !IsStartAlertGiven(entry, now)) KeepStartAlert(entry, null);
		}

		string key = string.Join('\n', planned.Select(item => $"{item.Alert}|{item.Part}|{item.At.ToUnixTimeSeconds() / 5}"));

		if (key == _plannedKey) return;

		_plannedKey = key;

		// First of all: what is due now must no longer be on the system's list when it is raised.
		effects.Actions.Insert(0, () => _surface.Plan(planned));
	}

	/// <summary>Decides what the single live presentation shows (or that it should go away).</summary>
	private void ScheduleLiveNotification(WatchEntry? focus, WatchedJourney? focusView,
		WatchedJourney? waiting, WatchedJourney? paused, bool run, DateTimeOffset now,
		TrackingStrings strings, PendingEffects effects)
	{
		LiveJourneyContent? content = null;

		if (focus is not null && focusView is not null)
		{
			string planId = focus.Info.PlanId;

			if (_dismissed.TryGetValue(planId, out string? dismissedState))
			{
				if (dismissedState == StateKey(focus))
				{
					// The user swiped it away; it returns when the situation changes.
					if (_liveKey is not null)
					{
						_liveKey = null;
						effects.Actions.Add(_surface.Dismiss);
					}

					_livePlanId = null;

					return;
				}

				_dismissed.Remove(planId);
			}

			content =
				SchutzengelLiveContent.Create(
					planId,
					focus.Snapshot,
					focus.Phase,
					focusView.LatestNotice,
					now,
					strings,
					_trackedDisruptions.TryGetValue(planId, out string? trackedDisruption) ? trackedDisruption : null);
		}
		else if (run)
		{
			content =
				waiting is not null
					? _entries.TryGetValue(waiting.PlanId, out WatchEntry? next) && next.Snapshot is { Stage: TripStage.NotStarted, NextRide: not null }
						? SchutzengelLiveContent.Create(waiting.PlanId, next.Snapshot, TrackingPhase.Planned, null, now, strings)
						: SchutzengelLiveContent.Waiting(waiting, strings)
					: SchutzengelLiveContent.Monitoring(strings);
		}
		else if (paused is not null && _entries.TryGetValue(paused.PlanId, out WatchEntry? pausedEntry))
		{
			// Nothing is monitored, but a surface that can resume from outside the app keeps the
			// paused journey in view (with its Resume button).
			if (_dismissed.TryGetValue(paused.PlanId, out string? pausedDismissed)
				&& pausedDismissed == StateKey(pausedEntry))
			{
				if (_liveKey is not null)
				{
					_liveKey = null;
					effects.Actions.Add(_surface.Dismiss);
				}

				_livePlanId = null;

				return;
			}

			_dismissed.Remove(paused.PlanId);

			content = SchutzengelLiveContent.Paused(paused, strings);
		}

		// A paused journey is shown, but it is not "the live journey" of the overview.
		_livePlanId =
			content is { PlanId.Length: > 0, Phase: not TrackingPhase.Paused } ? content.PlanId : null;

		if (content is null)
		{
			if (_liveKey is not null)
			{
				_liveKey = null;
				effects.Actions.Add(_surface.Dismiss);
			}

			return;
		}

		string key = content.Key;

		if (key == _liveKey) return;

		_liveKey = key;

		effects.Actions.Add(() => _surface.Show(content));
	}

	/// <summary>
	/// The paused journey a surface keeps in view when nothing else is shown: the preferred one, else the
	/// one departing first. Long-finished journeys are not worth a notification.
	/// </summary>
	private WatchedJourney? ChoosePaused(IReadOnlyList<WatchedJourney> views, WatchEntry? focus,
		WatchedJourney? waiting, bool run, DateTimeOffset now)
	{
		if (focus is not null || waiting is not null || run || !_surface.ShowsPaused) return null;

		List<WatchedJourney> candidates =
			[.. views.Where(
				view => view.Status == WatchStatus.Deactivated
					&& (view.Arrival is not { } arrival || arrival > now - TimeSpan.FromHours(6)))];

		return candidates.FirstOrDefault(view => view.PlanId == _preferredLive)
			?? candidates.OrderBy(view => view.Departure ?? DateTimeOffset.MaxValue).FirstOrDefault();
	}

	private static string StateKey(WatchEntry entry) => $"{entry.Phase}|{entry.Snapshot.EpisodeIndex}";

	private static bool Before(DateTimeOffset? left, DateTimeOffset? right) =>
		(left ?? DateTimeOffset.MaxValue) < (right ?? DateTimeOffset.MaxValue);

	private static int CompareViews(WatchedJourney left, WatchedJourney right)
	{
		int byStatus = Rank(left.Status).CompareTo(Rank(right.Status));

		if (byStatus != 0) return byStatus;

		int byTime =
			(left.Departure ?? DateTimeOffset.MaxValue).CompareTo(right.Departure ?? DateTimeOffset.MaxValue);

		// Finished journeys: most recent first.
		return left.Status == WatchStatus.Recent ? -byTime : byTime;
	}

	private static int Rank(WatchStatus status) =>
		status switch
		{
			WatchStatus.Active => 0,
			WatchStatus.Planned => 1,
			WatchStatus.Deactivated => 2,
			_ => 3
		};

	private static bool SameWatchlist(IReadOnlyList<WatchedJourney> left, List<WatchedJourney> right)
	{
		if (left.Count != right.Count) return false;

		for (int i = 0; i < left.Count; i++)
		{
			WatchedJourney a = left[i];
			WatchedJourney b = right[i];

			bool same =
				a.PlanId == b.PlanId
				&& a.JourneyKey == b.JourneyKey
				&& a.Origin == b.Origin
				&& a.Destination == b.Destination
				&& a.Departure == b.Departure
				&& a.Arrival == b.Arrival
				&& a.Status == b.Status
				&& a.Phase == b.Phase
				&& Math.Abs(a.Progress - b.Progress) < 0.005
				&& a.CurrentLine == b.CurrentLine
				&& a.NextStop == b.NextStop
				&& a.NextStopTime == b.NextStopTime
				&& a.LatestNotice == b.LatestNotice
				&& (a.Notices?.Count ?? 0) == (b.Notices?.Count ?? 0)
				&& a.Options == b.Options
				&& a.IsPeriodic == b.IsPeriodic
				&& a.Lines.SequenceEqual(b.Lines)
				&& (a.EnsuredChanges ?? []).SequenceEqual(b.EnsuredChanges ?? []);

			if (!same) return false;
		}

		return true;
	}
}
