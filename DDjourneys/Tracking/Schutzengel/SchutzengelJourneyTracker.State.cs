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
		PlanWake(views, run, now, effects);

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

		_presentable.Enqueue(effects);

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

		if (snapshot.Stage == TripStage.Riding && snapshot.EpisodeIndex > entry.GetOffCleared && !IsGiven(entry, snapshot.EpisodeIndex, now))
		{
			entry.GetOffCleared = snapshot.EpisodeIndex;
			effects.Actions.Add(() => _surface.ClearAlert(planId, JourneyAlertKind.GetOff));
		}

		// New notices since the last look, told apart by what they say. Those of the first load are no news.
		if (entry.NoticesLoaded)
		{
			if (!entry.NoticesSeeded)
			{
				entry.AlertedNotices.UnionWith(entry.Notices.Select(NoticeKey));
				entry.NoticesSeeded = true;
			}
			else
			{
				foreach (SchutzengelNotice notice in entry.Notices)
				{
					if (!entry.AlertedNotices.Add(NoticeKey(notice)) || IsOutrankedByGuarantee(entry, notice)) continue;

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
			}
		}

		// Each endangered change is told once when it gets tight and once when it is missed, however often its times waver.
		bool newRisk =
			phase == TrackingPhase.AtRisk
			&& !entry.AlertedRisks.Contains((snapshot.Risk?.EpisodeIndex ?? -1, true))
			&& entry.AlertedRisks.Add((snapshot.Risk?.EpisodeIndex ?? -1, snapshot.Risk is { Missed: true }));

		if (!entry.Seen)
		{
			entry.JoinedLate = status == WatchStatus.Active && start > now;

			return;
		}

		if (entry.LastStatus == WatchStatus.Planned && status == WatchStatus.Active)
		{
			if (options.StartActive && !IsGiven(entry, StartPart, now))
			{
				JourneyAlert alert = SchutzengelLiveContent.StartAlert(planId, snapshot, entry.Summary, start, strings);

				MarkGiven(entry, StartPart, now);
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
				now) && !IsGiven(entry, snapshot.EpisodeIndex, now))
		{
			MarkGiven(entry, snapshot.EpisodeIndex, now);

			string alighting = SchutzengelLiveContent.GetOffText(entry.Timeline?.Episodes ?? [], snapshot.EpisodeIndex, end, strings);

			bool gentle = _getOffAlarmSound is { } sound ? !sound() : false;

			effects.Actions.Add(
				() => _surface.ShowAlert(
					new JourneyAlert(planId, JourneyAlertKind.GetOff, strings.NotifGetOffAlertTitle,
						alighting, gentle)));
		}

		if (newRisk && alertable)
		{
			string text =
				snapshot.Risk is { } risk
					? string.Format(CultureInfo.CurrentCulture, risk.Missed ? strings.NotifMissedText : strings.NotifTightText, risk.Station)
					: latest?.Text ?? string.Empty;

			// The service may have told of the same tight change before the times showed it.
			bool told = problemAlerted
				|| snapshot.Risk is { Missed: false, Station: { Length: > 0 } station }
					&& entry.Notices.Any(notice => notice.Severity == SchutzengelNoticeSeverity.ConnectionRisk && notice.Text.Contains(station, StringComparison.OrdinalIgnoreCase));

			if (options.Problem && !told)
			{
				effects.Actions.Add(() => _surface.ShowAlert(new JourneyAlert(planId, JourneyAlertKind.Problem, strings.PhaseAtRisk, text)));
			}

			effects.Events.Add(new JourneyTrackingEvent(JourneyTrackingEventKind.RiskChanged, State(text)));
		}

		if (phase == entry.LastPhase) return;

		switch (phase)
		{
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

	private const string AlertsPrefix = "tracking.alerts.";

	/// <summary>The start alert among the alerts of a trip; the get-off alarm of a ride has the number of its episode.</summary>
	private const int StartPart = -1;

	/// <summary>
	/// The start alert and each get-off alarm come once per trip. Their moments are kept on the device, because the system
	/// raises them while the app is suspended or has ended: a moment that has passed counts as given.
	/// </summary>
	private static bool IsGiven(WatchEntry entry, int part, DateTimeOffset now) =>
		AlertsOf(entry).TryGetValue(part, out DateTimeOffset at) && at <= now;

	private static Dictionary<int, DateTimeOffset> AlertsOf(WatchEntry entry)
	{
		if (entry.AlertsAt is { } known) return known;

		Dictionary<int, DateTimeOffset> alerts = entry.AlertsAt = [];

		try
		{
			string[] stored = Preferences.Default.Get(AlertsPrefix + entry.Info.PlanId, string.Empty).Split('|');

			if (stored is not [var trip, var moments] || trip != (entry.Info.ActiveTripId ?? string.Empty)) return alerts;

			foreach (string item in moments.Split(','))
			{
				if (item.Split(':') is [var part, var at]
					&& int.TryParse(part, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int number)
					&& long.TryParse(at, NumberStyles.None, CultureInfo.InvariantCulture, out long seconds))
				{
					alerts[number] = DateTimeOffset.FromUnixTimeSeconds(seconds);
				}
			}
		}
		catch (Exception ex) { DiagnosticLog.Write($"[SCHUTZENGEL] Alerts of a journey unreadable: {ex.Message}"); }

		return alerts;
	}

	private static void KeepAlerts(WatchEntry entry)
	{
		try
		{
			string moments = string.Join(',', AlertsOf(entry).Select(item => string.Create(CultureInfo.InvariantCulture, $"{item.Key}:{item.Value.ToUnixTimeSeconds()}")));

			if (moments.Length == 0) Preferences.Default.Remove(AlertsPrefix + entry.Info.PlanId);
			else Preferences.Default.Set(AlertsPrefix + entry.Info.PlanId, $"{entry.Info.ActiveTripId}|{moments}");
		}
		catch (Exception ex) { DiagnosticLog.Write($"[SCHUTZENGEL] Alerts of a journey not kept: {ex.Message}"); }
	}

	private static void MarkGiven(WatchEntry entry, int part, DateTimeOffset now)
	{
		AlertsOf(entry)[part] = now;
		KeepAlerts(entry);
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

		foreach (WatchEntry entry in _entries.Values)
		{
			// To the second, as they are kept.
			Dictionary<int, DateTimeOffset> due = [];

			void Add(JourneyAlert alert, int part, DateTimeOffset at)
			{
				at = DateTimeOffset.FromUnixTimeSeconds(at.ToUnixTimeSeconds());

				if (at <= now || IsGiven(entry, part, now)) return;

				due[part] = at;
				planned.Add(new PlannedAlert(alert, part, at - _serverOffset));
			}

			if (views.Find(item => item.PlanId == entry.Info.PlanId) is
				{ Status: WatchStatus.Planned or WatchStatus.Active, Phase: not TrackingPhase.Cancelled } view)
			{
				if (entry.Info.Options.StartActive && view.Departure is { } departure)
				{
					Add(SchutzengelLiveContent.StartAlert(view.PlanId, entry.Snapshot, entry.Summary, departure, strings), StartPart,
						departure - (entry.JoinedLate ? LateStartLead : entry.Info.Options.StartLead));
				}

				for (int i = 0; lead > 0 && entry.Timeline is { } timeline && i <= timeline.LastReached; i++)
				{
					if (timeline.Episodes[i] is not { IsIndividual: false, To: { Name.Length: > 0, Effective: { } arrival } end }) continue;

					Add(new JourneyAlert(view.PlanId, JourneyAlertKind.GetOff, strings.NotifGetOffAlertTitle,
							SchutzengelLiveContent.GetOffText(timeline.Episodes, i, end, strings), gentle),
						i, arrival - TimeSpan.FromMinutes(lead));
				}
			}

			Dictionary<int, DateTimeOffset> kept = AlertsOf(entry);

			// What was still to come and no longer is (paused, switched off, cancelled) was not given.
			foreach ((int part, DateTimeOffset at) in kept)
			{
				if (at <= now) due[part] = at;
			}

			if (due.Count == kept.Count && due.All(item => kept.TryGetValue(item.Key, out DateTimeOffset at) && at == item.Value)) continue;

			entry.AlertsAt = due;
			KeepAlerts(entry);
		}

		string key = string.Join('\n', planned.Select(item => $"{item.Alert}|{item.Part}|{item.At.ToUnixTimeSeconds() / 5}"));

		if (key == _plannedKey) return;

		_plannedKey = key;

		// First of all: what is due now must no longer be on the system's list when it is raised.
		effects.Actions.Insert(0, () => _surface.Plan(planned));
	}

	/// <summary>The time last asked for; none yet, so that the first answer also replaces what an earlier run left.</summary>
	private DateTimeOffset? _wakeAt = DateTimeOffset.MinValue;

	/// <summary>How often a repeating journey's next trip is asked for: the service names it some time after the last one.</summary>
	private static readonly TimeSpan NextTripInterval = TimeSpan.FromHours(6);

	/// <summary>
	/// Tells a platform that can wake the app when to: before the next start, at the next moment of a journey under way,
	/// and now and then for the next trip of a repeating journey.
	/// </summary>
	private void PlanWake(List<WatchedJourney> views, bool run, DateTimeOffset now, PendingEffects effects)
	{
		if (!_runtime.CanWake || _planListSyncedAt == DateTimeOffset.MinValue) return;

		DateTimeOffset? next = run && _nextMoment < DateTimeOffset.MaxValue ? _nextMoment.AddSeconds(1) : null;

		foreach (WatchedJourney view in views)
		{
			if (view.Status != WatchStatus.Planned || !_entries.TryGetValue(view.PlanId, out WatchEntry? entry)) continue;

			DateTimeOffset? at =
				view.Departure > now ? view.Departure - entry.Info.Options.StartLead - MonitorWindow
					: view is { IsPeriodic: true, Arrival: { } arrival } && arrival < now
						? arrival + (NextTripInterval * (Math.Floor((now - arrival) / NextTripInterval) + 1))
						: null;

			if (at > now && !(at >= next)) next = at;
		}

		next -= _serverOffset;

		if (next == _wakeAt || (next - _wakeAt)?.Duration() < TimeSpan.FromSeconds(5)) return;

		_wakeAt = next;
		effects.Actions.Add(() => _runtime.WakeAt(next));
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
					_trackedDisruptions.TryGetValue(planId, out string? trackedDisruption) ? trackedDisruption : null,
					focus.AnsweredAt is { } answered && now - answered > StaleAfter ? answered : null);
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

		if (key == _liveKey && !_showAgain) return;

		_showAgain = false;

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
