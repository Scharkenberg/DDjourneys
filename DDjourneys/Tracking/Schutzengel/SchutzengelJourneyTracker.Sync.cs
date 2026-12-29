using DDjourneys.Core.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text.Json;
using DDjourneys.Core.Providers.Abstractions;
using DDjourneys.Core.Providers;
using DDjourneys.Core.Providers.Vvo;
using DDjourneys.Core.Tracking;
using DDjourneys.Core.Services;
using DDjourneys.Core.Tracking.Live;
using DDjourneys.Localization;
using DDjourneys.Support;

namespace DDjourneys.Tracking.Schutzengel;

internal sealed partial class SchutzengelJourneyTracker
{
	// ----- Synchronisation (always called with the gate held) -----

	private async Task RunAsync(Func<Task<PendingEffects>> work, CancellationToken cancellationToken)
	{
		PendingEffects effects;

		await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);

		try
		{
			effects = await work().ConfigureAwait(false);
		}
		finally
		{
			_gate.Release();
		}

		Dispatch(effects);
	}

	private async Task<PendingEffects> SyncAsync(bool force, CancellationToken cancellationToken)
	{
		if (!await _api.HasAccountAsync(cancellationToken).ConfigureAwait(false))
		{
			// No token (yet, or the store could not be read just now): nothing can be asked, but what is known stays.
			// Plans of an account that really is gone are dropped once a new account's list and the direct question
			// say so (see SyncPlanListAsync).
			return Recompute();
		}

		DateTimeOffset localNow = DateTimeOffset.UtcNow;

		// Every journey page that opens polls for its follow state: opening a few results in a row asked every followed
		// plan's trip each time. A periodic pass this soon after the last one has nothing new to learn.
		if (!force && localNow - _tripsSyncedAt < PollFloor) return Recompute();

		await SendUnsentAsync(cancellationToken).ConfigureAwait(false);

		if (force || localNow - _clockSyncedAt >= ClockInterval)
		{
			await SyncClockAsync(localNow, cancellationToken).ConfigureAwait(false);
		}

		if (force || localNow - _planListSyncedAt >= PlanListInterval || _entries.Count == 0)
		{
			try
			{
				await SyncPlanListAsync(localNow, cancellationToken).ConfigureAwait(false);
			}
			catch (Exception ex) when (!force && _entries.Count > 0 && ex is not OperationCanceledException)
			{
				// The list is down, the known plans are not: their trips are still polled. A forced refresh
				// (a person's pull) keeps reporting the failure.
				DiagnosticLog.Write($"[SCHUTZENGEL] Plan list unavailable, polling the known plans: {ex.Message}");
			}
		}

		if (_entries.Count > 0)
		{
			cancellationToken.ThrowIfCancellationRequested();

			// The plans are independent of each other: a few at a time shortens every sync (and with it the time the
			// radio is on). Authentication is serialised by the api's own gate, so a 401 is still handled once.
			await Parallel.ForEachAsync(
				_entries.Values.ToList(),
				new ParallelOptions { MaxDegreeOfParallelism = 3, CancellationToken = cancellationToken },
				async (entry, token) =>
				{
					await LoadSummaryAsync(entry, token).ConfigureAwait(false);
					await LoadTripAsync(entry, token).ConfigureAwait(false);
				}).ConfigureAwait(false);

			_tripsSyncedAt = localNow;
		}

		// B4: the periodic pass checks the ride lines of the live journey (the auto-watch of W1-B4b); a forced
		// refresh stays what it is - no extra work on a person's pull.
		if (!force)
		{
			await CheckWatchedLinesAsync(cancellationToken).ConfigureAwait(false);
		}

		return Recompute();
	}

	/// <summary>
	/// The auto-watch of W1-B4b: the ride lines of the journey the live presentation shows join the stored
	/// watched lines for one check (<see cref="WatchedLines.CheckTrackedAsync"/> answers exactly the CHANGED
	/// ones; the first sight is a baseline, never news), piggybacked on the periodic sync and throttled to
	/// <see cref="WatchedLinesInterval"/>. A change adds one line to the live notification; the content key
	/// changes with it, so the update runs through the live presentation exactly once - no notification storm.
	/// </summary>
	private async Task CheckWatchedLinesAsync(CancellationToken cancellationToken)
	{
		if (_network is null || _providers is null) return;

		DateTimeOffset now = DateTimeOffset.UtcNow;

		if (now - _watchedLinesCheckedAt < WatchedLinesInterval) return;

		string? planId = _livePlanId;

		if (planId is not { Length: > 0 } || !_entries.TryGetValue(planId, out WatchEntry? entry)
			|| entry.Status != WatchStatus.Active // a journey that only waits shows no disruption line
			|| entry.Summary?.Lines is not { Count: > 0 } lines)
		{
			return;
		}

		try
		{
			// Schutzengel is the DVB/VVO service, so the check belongs to the VVO whichever provider is selected.
			using (_providers.Override(VvoProviderInfo.Id))
			{
				IReadOnlyList<LineDisruptionChange>? changed =
					await WatchedLines.CheckTrackedAsync(_network, VvoProviderInfo.Id, lines, cancellationToken)
						.ConfigureAwait(false);

				if (changed is null)
				{
					// Another check held the gate: try again on the next pass, not in five minutes.
					return;
				}

				_watchedLinesCheckedAt = now;

				if (changed.Count > 0)
				{
					// Only a disruption that is active is news; a change that only ended disruptions clears the line.
					string[] disrupted = [.. changed.Where(change => change.Active.Count > 0).Select(change => change.LineName)];

					if (disrupted.Length > 0)
					{
						_trackedDisruptions[planId] = string.Format(CultureInfo.CurrentCulture,
							LocalizationService.Current.CurrentStrings.WatchedLines.TrackedDisruption,
							string.Join(", ", disrupted));
					}
					else
					{
						_trackedDisruptions.TryRemove(planId, out _);
					}
				}
			}
		}
		catch (OperationCanceledException)
		{
			throw;
		}
		catch (Exception ex)
		{
			_watchedLinesCheckedAt = now;
			DiagnosticLog.Write($"[SCHUTZENGEL] Watched lines check failed: {ex.Message}");
		}
	}

	private const string UnsentKey = "tracking.unsent";

	/// <summary>Per plan the last pause, resume or stop the service does not know of yet; kept on the device.</summary>
	private Dictionary<string, string> Unsent => field ??= LoadUnsent();

	private static Dictionary<string, string> LoadUnsent()
	{
		try
		{
			return Preferences.Default.Get(UnsentKey, string.Empty).Split('\n').Select(line => line.Split('|', 2))
				.Where(parts => parts.Length == 2).ToDictionary(parts => parts[1], parts => parts[0], StringComparer.Ordinal);
		}
		catch (Exception ex)
		{
			DiagnosticLog.Write($"[SCHUTZENGEL] Unsent actions unreadable: {ex.Message}");

			return new(StringComparer.Ordinal);
		}
	}

	private void KeepUnsent()
	{
		try
		{
			if (Unsent.Count == 0) Preferences.Default.Remove(UnsentKey);
			else Preferences.Default.Set(UnsentKey, string.Join('\n', Unsent.Select(item => $"{item.Value}|{item.Key}")));
		}
		catch (Exception ex) { DiagnosticLog.Write($"[SCHUTZENGEL] Unsent actions not kept: {ex.Message}"); }
	}

	/// <summary>Tells the service what was done on the device. A refusal is thrown; what could not be sent waits for the next sync.</summary>
	private async Task SendUnsentAsync(CancellationToken cancellationToken)
	{
		foreach ((string planId, string action) in Unsent.ToList())
		{
			try
			{
				using JsonDocument response =
					action switch
					{
						TrackingActions.Stop => await _api.DeletePlanAsync(planId, cancellationToken).ConfigureAwait(false),
						TrackingActions.Pause => await _api.DeactivateAsync(planId, cancellationToken).ConfigureAwait(false),
						_ => await _api.ActivateAsync(planId, cancellationToken).ConfigureAwait(false)
					};
			}
			catch (Exception ex) when (ex is TimeoutException or IOException or HttpRequestException { StatusCode: null or >= HttpStatusCode.InternalServerError })
			{
				DiagnosticLog.Write($"[SCHUTZENGEL] '{action}' waits for the network: {ex.Message}");

				return;
			}
			catch (HttpRequestException ex) when (action == TrackingActions.Stop && ex.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone)
			{
				// Gone already.
			}
			catch (HttpRequestException)
			{
				// Refused: the next list says how it stands.
				Unsent.Remove(planId);
				KeepUnsent();

				throw;
			}

			Unsent.Remove(planId);
			KeepUnsent();
		}
	}

	private async Task SyncClockAsync(DateTimeOffset localNow, CancellationToken cancellationToken)
	{
		try
		{
			DateTimeOffset asked = DateTimeOffset.UtcNow;

			using JsonDocument time = await _api.GetServerTimeAsync(cancellationToken).ConfigureAwait(false);

			// The answer belongs to the middle of the exchange, not to its start (a slow answer would shift the
			// clock by its latency); an offset of more than a day is an unreadable answer, not a wrong device clock.
			DateTimeOffset middle = asked + ((DateTimeOffset.UtcNow - asked) / 2);

			if (SchutzengelTime.ReadServerOffset(time.RootElement, middle) is { } offset
				&& offset.Duration() <= MaxClockOffset)
			{
				_serverOffset = offset;
				_clockSyncedAt = localNow;
			}
		}
		catch (Exception ex) when (ex is not OperationCanceledException)
		{
			// The device clock is usually right; keep the last known offset.
			DiagnosticLog.Write($"[SCHUTZENGEL] Server time unavailable: {ex.Message}");
		}
	}

	private async Task SyncPlanListAsync(DateTimeOffset localNow, CancellationToken cancellationToken)
	{
		using JsonDocument document = await _api.GetAllPlansAsync(cancellationToken).ConfigureAwait(false);

		IReadOnlyList<SchutzengelPlanInfo> plans = SchutzengelPlanList.Parse(document.RootElement);
		if (!SchutzengelPlanList.HasValidShape(document.RootElement))
		{
			throw new InvalidDataException("Schutzengel returned an invalid plan-list response.");
		}

		_planListSyncedAt = localNow;

		HashSet<string> known = plans.Select(plan => plan.PlanId).ToHashSet(StringComparer.Ordinal);

		foreach (string vanished in _entries.Keys.Where(id => !known.Contains(id)).ToList())
		{
			if (!await IsGoneAsync(vanished, cancellationToken).ConfigureAwait(false))
			{
				// The service still answers for it (or cannot be asked): the list was incomplete, the plan stays.
				_missingPlanCounts.Remove(vanished);

				DiagnosticLog.Write($"[SCHUTZENGEL] Plan {vanished} is missing from the list but still known; kept.");

				continue;
			}

			int missing = _missingPlanCounts.TryGetValue(vanished, out int count) ? count + 1 : 1;
			bool listedLongAgo =
				!_lastListed.TryGetValue(vanished, out DateTimeOffset seen) || localNow - seen >= VanishGrace;

			if (missing >= MissingPlanConfirmations && listedLongAgo)
			{
				_missingPlanCounts.Remove(vanished);
				_lastListed.Remove(vanished);
				Forget(vanished);
			}
			else
			{
				_missingPlanCounts[vanished] = missing;
			}
		}

		foreach (SchutzengelPlanInfo listed in plans)
		{
			SchutzengelPlanInfo plan = listed;

			// What was done on the device and has not reached the service yet outranks its list.
			if (Unsent.TryGetValue(plan.PlanId, out string? action))
			{
				if (action == TrackingActions.Stop) continue;

				plan = plan with { Deactivated = action == TrackingActions.Pause };
			}

			_missingPlanCounts.Remove(plan.PlanId);
			_lastListed[plan.PlanId] = localNow;
			if (_entries.TryGetValue(plan.PlanId, out WatchEntry? entry))
			{
				entry.Info = plan;
			}
			else
			{
				_entries[plan.PlanId] = new WatchEntry(plan);
			}
		}
	}

	/// <summary>
	/// Asks the service directly about a plan the list did not show. True only when it says that the plan does not exist
	/// (not found, gone, refused, or an empty answer); a network failure, a server error or any answer with content
	/// means "not known to be gone".
	/// </summary>
	private async Task<bool> IsGoneAsync(string planId, CancellationToken cancellationToken)
	{
		try
		{
			using JsonDocument document = await _api.GetPlanAsync(planId, cancellationToken).ConfigureAwait(false);

			JsonElement root = document.RootElement;

			return root.ValueKind == JsonValueKind.Null
				|| (root.ValueKind == JsonValueKind.Object && !root.EnumerateObject().Any())
				|| (root.ValueKind == JsonValueKind.Array && root.GetArrayLength() == 0);
		}
		catch (HttpRequestException ex)
			when (ex.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone or HttpStatusCode.BadRequest or HttpStatusCode.Forbidden)
		{
			DiagnosticLog.Write($"[SCHUTZENGEL] Plan {planId}: the service says it does not exist ({(int)ex.StatusCode.Value}).");

			return true;
		}
		catch (Exception ex) when (ex is not OperationCanceledException)
		{
			DiagnosticLog.Write($"[SCHUTZENGEL] Plan {planId}: could not be asked about ({ex.Message}).");

			return false;
		}
	}

	private async Task LoadSummaryAsync(WatchEntry entry, CancellationToken cancellationToken)
	{
		if (entry.SummaryLoaded) return;

		try
		{
			using JsonDocument document =
				await _api.GetPlanAsync(entry.Info.PlanId, cancellationToken).ConfigureAwait(false);

			entry.Summary = SchutzengelRawSummaryParser.ParsePlanRawData(document.RootElement);
			entry.Timeline?.SetEnsured(entry.Summary?.EnsuredChanges);
			entry.SummaryLoaded = true;
		}
		catch (Exception ex) when (ex is not OperationCanceledException)
		{
			DiagnosticLog.Write($"[SCHUTZENGEL] Plan {entry.Info.PlanId}: raw data unavailable: {ex.Message}");
		}
	}

	/// <summary>The realtime and notification poll of the reference client for one plan.</summary>
	private async Task LoadTripAsync(WatchEntry entry, CancellationToken cancellationToken)
	{
		SchutzengelPlanInfo info = entry.Info;

		if (info.Deactivated || info.ActiveTripId is not { Length: > 0 } tripId) return;

		// A journey that is over needs no more answers - once an answer has said so. An end that only the clock
		// reached (offline across the planned arrival) is asked about a while longer: a late delay may still show.
		if (entry.Status is WatchStatus.Recent
			&& (entry.EndConfirmed
				|| entry.Timeline?.End is not { } lastEnd
				|| Now - lastEnd > UnconfirmedEndPolling))
		{
			return;
		}

		if (!string.Equals(entry.TripId, tripId, StringComparison.Ordinal))
		{
			// A periodic plan moved on to its next trip.
			entry.TripId = tripId;
			entry.Timeline = null;
			entry.Notices = [];
			entry.NoticeCount = 0;
			entry.NoticesLoaded = false;
			entry.NoticesSeeded = false;
			entry.AlertedNotices.Clear();
			entry.AlertedRisks.Clear();
			entry.LastEpisode = -1;
			entry.GetOffCleared = 0;
			entry.JoinedLate = false;
			entry.StartAlertCleared = false;
			entry.AlertsAt = null;
			entry.AnsweredAt = null;
			entry.EndConfirmed = false;
			_trackedDisruptions.TryRemove(info.PlanId, out _);
		}

		// Like the reference client: no plans of a later day, once their start is known. A journey that began
		// yesterday and runs past midnight is still under way and keeps being asked about.
		if (entry.Timeline?.Start is { } start
			&& Support.Format.ToWall(start).Date > Support.Format.ToWall(Now).Date)
		{
			return;
		}

		try
		{
			string? version = entry.Timeline?.DataVersion?.ToString(CultureInfo.InvariantCulture);
			int? count = version is null ? null : entry.NoticeCount;

			using (SchutzengelResponse realtime =
				await _api.FetchRealtimeAsync(tripId, version, count, cancellationToken).ConfigureAwait(false))
			{
				if (realtime.StatusCode != HttpStatusCode.Created
					&& TripTimeline.TryParse(realtime.Root, entry.Timeline, out TripTimeline timeline))
				{
					timeline.SetEnsured(entry.Summary?.EnsuredChanges);
					timeline.GoOnFrom(entry.Timeline);
					entry.Timeline = timeline;
				}
			}

			entry.AnsweredAt = Now;

			// This answer is as fresh as it gets: an end in the past is now the service's word, not a guess.
			entry.EndConfirmed = entry.Timeline?.End is { } confirmed && confirmed < Now;

			// Asked with the SAME version and count as the realtime call, like the reference client: the version the
			// answer just brought would tell the service "nothing new" about the very notices that came with it.
			using SchutzengelResponse notices =
				await _api.FetchNotificationsAsync(tripId, version, count, cancellationToken).ConfigureAwait(false);

			if (notices.StatusCode != HttpStatusCode.NoContent
				&& notices.Root.ValueKind == JsonValueKind.Array)
			{
				entry.Notices = [.. SchutzengelNotices.Parse(notices.Root)];

				if (DiagnosticLog.Enabled)
				{
					foreach (SchutzengelNotice notice in entry.Notices.Skip(entry.NoticeCount))
					{
						DiagnosticLog.Write($"[SCHUTZENGEL] Notice ({notice.Severity}) title '{notice.Title}' message '{notice.Message}'");
					}
				}
				entry.NoticeCount = notices.Root.GetArrayLength();
				entry.NoticesLoaded = true;
			}
			else if (notices.StatusCode is HttpStatusCode.NoContent or HttpStatusCode.NotFound)
			{
				// 404: the service keeps no notifications for this trip (yet) - nothing to show, nothing failed.
				entry.NoticesLoaded = true;
			}
		}
		catch (Exception ex) when (ex is not OperationCanceledException)
		{
			// One broken trip must not stall the others; its cached data keeps being displayed.
			DiagnosticLog.Write($"[SCHUTZENGEL] Plan {info.PlanId}: trip update failed: {ex.Message}");
		}
	}

	private void Forget(string planId)
	{
		_entries.Remove(planId);

		// The ends of the journey went with it; a recovery search has nothing to add to anymore.
		FollowedEndpoints.Forget(planId);

		// So did its rides and its walks at both ends: kept per plan on the device, and never dropped before.
		FollowedRides.Forget(planId);
		FollowedWalks.Forget(planId);
		_dismissed.Remove(planId);
		_dismissedNotices.Remove(planId);
		_trackedDisruptions.TryRemove(planId, out _);

		try
		{
			Preferences.Default.Remove(DismissedNoticePrefix + planId);
			Preferences.Default.Remove(AlertsPrefix + planId);
		}
		catch (Exception ex)
		{
			DiagnosticLog.Write($"[SCHUTZENGEL] Dismissed notice not cleared: {ex.Message}");
		}

		if (_preferredLive == planId)
		{
			_preferredLive = null;
			SavePreferredLive(null);
		}

		// Notifications are posted by Dispatch; clearing is cheap and idempotent.
		_pendingForgotten.Add(planId);
	}
}
