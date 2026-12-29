using DDjourneys.Core.Api;
using DDjourneys.Core.Diagnostics;
using System.Net;
using System.Text.Json;
using DDjourneys.Core.Models;
using DDjourneys.Core.Providers.Abstractions;
using DDjourneys.Core.Providers;
using DDjourneys.Core.Providers.Vvo;
using DDjourneys.Core.Tracking;
using DDjourneys.Core.Providers.Vvo.Models;
using DDjourneys.Core.Services;
using DDjourneys.Core.Storage;
using DDjourneys.Core.Tracking.Live;
using DDjourneys.Support;
using Location = DDjourneys.Core.Models.Location;

namespace DDjourneys.Tracking.Schutzengel;

/// <summary>
/// Keeps the watchlist of followed journeys in sync with the Schutzengel service and turns it into
/// a live presentation and alerts.
///
/// The class is platform-agnostic. What a platform contributes comes in through three seams:
/// <see cref="ILiveJourneySurface"/> (how live state and alerts are shown),
/// <see cref="ITrackingRuntime"/> (keeping polling alive, e.g. an Android foreground service) and
/// <see cref="INotificationAccess"/> (notification permission). Platform components that DI does
/// not create reach it through <see cref="TrackingCallbackBridge"/>.
///
/// The service owns the plans (<c>plansMinimal</c>, <c>planRawData</c>); this class only caches
/// what it needs, so the overview survives process death without any local persistence besides the
/// anonymous account token. Like the reference client it polls <c>planRealtime</c> and
/// <c>notifications</c> with the last <c>data_version</c> / <c>notification_count</c>, keeps a server
/// clock offset and derives progress from the clock between polls.
///
/// All state is guarded by <see cref="_gate"/>. Events, notifications and the foreground service are
/// only touched after the gate has been released.
/// </summary>
internal sealed partial class SchutzengelJourneyTracker : IJourneyTracker, ITrackingCallbacks, IDisposable
{
	private static readonly TimeSpan SyncInterval = TimeSpan.FromSeconds(60);

	/// <summary>While every followed journey only waits for its start (none under way, the next one more than
	/// <see cref="CalmMargin"/> before its start), the service is asked this seldom: nothing shown changes.</summary>
	private static readonly TimeSpan CalmSyncInterval = TimeSpan.FromMinutes(5);
	private static readonly TimeSpan CalmMargin = TimeSpan.FromMinutes(45);

	/// <summary>Until then the loop syncs at the calm rate (set by every recompute; MinValue while a journey is under way).</summary>
	private DateTimeOffset _calmUntil = DateTimeOffset.MinValue;
	private static readonly TimeSpan RenderInterval = TimeSpan.FromSeconds(10);

	/// <summary>
	/// With the app out of sight only what is due wakes the work: a pass comes at the next moment of a journey (start,
	/// ride, change, get-off alarm, arrival), and mid-ride or long before a start the service is asked this seldom.
	/// </summary>
	private static readonly TimeSpan HiddenSyncInterval = TimeSpan.FromMinutes(3);
	private static readonly TimeSpan SavingSyncInterval = TimeSpan.FromMinutes(5);

	/// <summary>A surface that plans its alerts with the system needs no look every ten seconds.</summary>
	private static readonly TimeSpan HiddenLookInterval = TimeSpan.FromSeconds(30);

	/// <summary>The moments of the followed journeys around the last pass, in service time (set by every recompute).</summary>
	private DateTimeOffset _lastMoment = DateTimeOffset.MinValue;
	private DateTimeOffset _nextMoment = DateTimeOffset.MaxValue;
	private bool _atRisk;
	private bool _underWay;
	private static readonly TimeSpan PlanListInterval = TimeSpan.FromMinutes(5);
	private static readonly TimeSpan ClockInterval = TimeSpan.FromMinutes(10);

	/// <summary>
	/// How often the ride lines of the live journey are checked while it is under way (the loop syncs every
	/// minute; the auto-watch piggybacks at most this often - no second loop).
	/// </summary>
	private static readonly TimeSpan WatchedLinesInterval = TimeSpan.FromMinutes(5);
	/// <summary>
	/// A plan that the list of the service no longer shows is forgotten only after this many lists in a row have missed
	/// it, at least <see cref="VanishGrace"/> after it was last listed, and while a direct question about it is answered
	/// with "no such plan". The list alone is not trusted: a plan that is still being watched (and notified) must never
	/// vanish from the overview because one answer was incomplete.
	/// </summary>
	private const int MissingPlanConfirmations = 3;

	private static readonly TimeSpan VanishGrace = TimeSpan.FromMinutes(10);

	/// <summary>
	/// A journey is watched in the background from this long before its alert lead time on.
	/// Without push messages the app has to be running to notice a delay of the start; where the system can wake it
	/// (<see cref="ITrackingRuntime.CanWake"/>), it waits asleep until shortly before.
	/// </summary>
	private TimeSpan MonitorWindow => _runtime.CanWake ? TimeSpan.FromMinutes(30) : TimeSpan.FromHours(2);

	/// <summary>With no answer for this long, the live presentation says how old its times are.</summary>
	private static readonly TimeSpan StaleAfter = TimeSpan.FromMinutes(10);

	private readonly IJourneyProvider _provider;
	private readonly SchutzengelApi _api;
	private readonly TrackingCallbackBridge _bridge;
	private readonly ILiveJourneySurface _surface;
	private readonly ITrackingRuntime _runtime;
	private readonly INotificationAccess _access;
	private readonly HttpClient? _ownedHttp;

	private readonly SemaphoreSlim _gate = new(1, 1);
	private readonly Dictionary<string, WatchEntry> _entries = new(StringComparer.Ordinal);
	private readonly Dictionary<string, int> _missingPlanCounts = new(StringComparer.Ordinal);
	private readonly Dictionary<string, DateTimeOffset> _lastListed = new(StringComparer.Ordinal);
	private readonly Dictionary<string, string> _dismissed = new(StringComparer.Ordinal);

	/// <summary>Per plan: the notice (time and text) the user swiped away.</summary>
	private readonly Dictionary<string, string> _dismissedNotices = new(StringComparer.Ordinal);

	// B4: the disruption line of the live journey's ride lines (the auto-watch of W1-B4b) - one line of
	// the live notification, from the change until the journey is forgotten.
	private readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> _trackedDisruptions = new(StringComparer.Ordinal);

	private DateTimeOffset _watchedLinesCheckedAt;
	private readonly TrackingEventBroadcaster<JourneyTrackingEvent> _events = new();

	private readonly List<string> _pendingForgotten = [];

	private readonly Lock _runtimeGate = new();

	private volatile IReadOnlyList<WatchedJourney> _watched = [];

	private TimeSpan _serverOffset = TimeSpan.Zero;

	private static readonly TimeSpan MaxClockOffset = TimeSpan.FromDays(1);

	/// <summary>How long a journey that looks over is still asked about when no answer has confirmed its end.</summary>
	private static readonly TimeSpan UnconfirmedEndPolling = TimeSpan.FromHours(2);
	private DateTimeOffset _clockSyncedAt = DateTimeOffset.MinValue;
	private DateTimeOffset _planListSyncedAt = DateTimeOffset.MinValue;
	private DateTimeOffset _tripsSyncedAt = DateTimeOffset.MinValue;

	/// <summary>The shortest gap between two periodic passes (the followed-journeys page asks every 15 s at the most).</summary>
	private static readonly TimeSpan PollFloor = TimeSpan.FromSeconds(10);
	private string? _liveKey;
	private volatile bool _showAgain;

	// The user's choice for the live presentation (null: automatic) and what it shows right now.
	private volatile string? _preferredLive = LoadPreferredLive();
	private volatile string? _livePlanId;

	// Immutable copy of the cached trips for readers outside the gate (GetTrip).
	private volatile Dictionary<string, TripTimeline> _timelines = new(StringComparer.Ordinal);

	private readonly Func<int>? _defaultLeadMinutes;

	// The recovery search of a missed connection (null on the test setup: the fallback opens the overview).
	private readonly LocationService? _locations;
	private readonly PlannerLauncher? _planner;
	private readonly TrackedJourneyNavigator? _navigator;

	// B4: the auto-watch of the live journey's ride lines (null in the test setup) - the network the check
	// fetches through and the registry that scopes the fetch to the VVO.
	private readonly NetworkService? _network;
	private readonly ProviderRegistry? _providers;

	// B5: the get-off alarm (null in the test setup: the default lead applies, the alarm sounds).
	private readonly Func<int>? _getOffLeadMinutes;
	private readonly Func<bool>? _getOffAlarmSound;

	private static readonly TimeSpan RecoveryLookupTimeout = TimeSpan.FromSeconds(8);

	private CancellationTokenSource? _loopCancellation;
	private Task? _loop;
	private bool _runWanted;
	private bool _serviceRunning;

	// The system ended the keep-alive (a dataSync time-out, a refused start): no new start from the render
	// passes, which would fail again every 10 s in the background; the next resume tries once more.
	private bool _serviceStoppedBySystem;
	private bool _disposed;

	public SchutzengelJourneyTracker(IJourneyProvider journeyProvider, TrackingCallbackBridge bridge,
		ILiveJourneySurface surface, ITrackingRuntime runtime, INotificationAccess access,
		HttpClient? http = null, Func<int>? defaultLeadMinutes = null, LocationService? locations = null,
		PlannerLauncher? planner = null, TrackedJourneyNavigator? navigator = null,
		NetworkService? network = null, ProviderRegistry? providers = null,
		Func<int>? getOffLeadMinutes = null, Func<bool>? getOffAlarmSound = null)
	{
		_defaultLeadMinutes = defaultLeadMinutes;
		_getOffLeadMinutes = getOffLeadMinutes;
		_getOffAlarmSound = getOffAlarmSound;
		_locations = locations;
		_planner = planner;
		_navigator = navigator;
		_network = network;
		_providers = providers;
		_provider = journeyProvider;
		_bridge = bridge ?? throw new ArgumentNullException(nameof(bridge));
		_surface = surface;
		_runtime = runtime;
		_access = access;

		// A client this class created is also this class's to dispose.
		_ownedHttp = http is null ? new HttpClient(ApiClient.CreateHandler(), disposeHandler: true) : null;

		_api = new SchutzengelApi(http ?? _ownedHttp!, SchutzengelTokenStore.GetAsync, SchutzengelTokenStore.SetAsync);

		// Platform components that DI does not create reach the tracker through the bridge.
		_bridge.Attach(this);
	}

	public bool IsAvailable => true;

	public bool HasLiveSurface => _surface.IsSupported;

	public string? LivePlanId => _livePlanId;

	public string? PreferredLivePlanId => _preferredLive;

	public IAsyncEnumerable<JourneyTrackingEvent> Events => _events.SubscribeAsync();

	public IReadOnlyList<WatchedJourney> Watched => _watched;

	public event EventHandler? WatchedChanged;

	private DateTimeOffset Now => DateTimeOffset.UtcNow + _serverOffset;

	// ----- Queries -----

	public WatchedJourney? Find(Journey journey)
	{
		// A journey joined from parts is followed when every part is: its state is the first part's.
		if (journey.Parts is { Count: > 1 } parts)
		{
			WatchedJourney?[] found = [.. parts.Select(Find)];

			return found.All(item => item is not null) ? found[0] : null;
		}

		string? key = JourneyFingerprint.Of(journey);

		return key is null
			? null
			: _watched.FirstOrDefault(item => string.Equals(item.JourneyKey, key, StringComparison.Ordinal));
	}

	public async Task<bool> CanNotifyAsync(CancellationToken cancellationToken = default)
	{
		try
		{
			return await _access.CanNotifyAsync(cancellationToken).ConfigureAwait(false);
		}
		catch (Exception ex) when (ex is not OperationCanceledException)
		{
			DiagnosticLog.Write($"[SCHUTZENGEL] Notification state unreadable: {ex.Message}");

			return false;
		}
	}

	public bool RunsHidden => _runtime.RunsHidden;

	public TrackedTrip? GetTrip(string planId)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(planId);

		// No gate: the snapshot is replaced as a whole after every recomputation, and a trip is
		// immutable, so the course moves on with the clock between polls.
		return _timelines.TryGetValue(planId, out TripTimeline? timeline)
			? timeline.Describe(planId, Now)
			: null;
	}

	public Task SetPreferredLivePlanAsync(string? planId, CancellationToken cancellationToken = default) =>
		RunAsync(
			() =>
			{
				string? choice = string.IsNullOrWhiteSpace(planId) ? null : planId;

				if (choice is not null && !_entries.ContainsKey(choice))
				{
					choice = null;
				}

				_preferredLive = choice;
				SavePreferredLive(choice);

				PendingEffects effects = Recompute();

				// The choice itself is part of what the overview shows.
				effects.WatchlistChanged = true;

				return Task.FromResult(effects);
			},
			cancellationToken);

	// ----- Commands -----

	public async Task<WatchedJourney> FollowAsync(Journey journey, string? replacesPlanId = null,
		CancellationToken cancellationToken = default)
	{
		// A journey joined from parts (through a stop-over no provider could plan in one piece): each part is a
		// journey of the provider with its own route, and each is followed; the first one stands for the whole.
		if (journey.Parts is { Count: > 1 } parts)
		{
			WatchedJourney? first = null;
			List<string> added = [];

			try
			{
				foreach (Journey part in parts)
				{
					bool known = Find(part) is not null;
					WatchedJourney followed =
						await FollowAsync(part, first is null ? replacesPlanId : null, cancellationToken)
						.ConfigureAwait(false);

					if (!known) added.Add(followed.PlanId);

					first ??= followed;
				}
			}
			catch
			{
				// All or nothing: half a journey would ring while its bell says that it is not followed.
				foreach (string part in added)
				{
					try { await DeleteAsync(part, CancellationToken.None).ConfigureAwait(false); }
					catch (Exception ex) { DiagnosticLog.Write($"[SCHUTZENGEL] Part of a journey not taken back: {ex.Message}"); }
				}

				throw;
			}

			return first!;
		}

		await RequestNotificationPermissionAsync().ConfigureAwait(false);

		string? key = JourneyFingerprint.Of(journey);
		string planId;

		List<PendingEffects> effects = [with(capacity: 2)];

		await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);

		try
		{
			await _api.EnsureAuthenticatedAsync(cancellationToken).ConfigureAwait(false);

			effects.Add(await SyncAsync(force: true, cancellationToken).ConfigureAwait(false));

			WatchEntry? existing =
				key is null
					? null
					: _entries.Values.FirstOrDefault(
						entry => string.Equals(entry.Summary?.Fingerprint, key, StringComparison.Ordinal));

			if (existing is not null)
			{
				planId = existing.Info.PlanId;

				if (existing.Info.Deactivated)
				{
					using JsonDocument activated =
						await _api.ActivateAsync(planId, cancellationToken).ConfigureAwait(false);
				}
			}
			else
			{
				// An alternative to a followed plan links to that plan's trip (the original is then no longer listed).
				string? tripReference =
					replacesPlanId is not null
					&& _entries.TryGetValue(replacesPlanId, out WatchEntry? replaced)
						? replaced.Info.ActiveTripId
						: null;

				// The service follows vehicles; the bike to the stop counts as the way there (FollowedWalks).
				planId = await CreatePlanAsync(BikeFeeder.WithoutBike(journey), tripReference, cancellationToken).ConfigureAwait(false);
			}

			// Before the plan shows up in the list: its first progress already counts the walks.
			FollowedWalks.Save(planId, journey);
			if (_entries.TryGetValue(planId, out WatchEntry? known))
			{
				known.WalksLoaded = false;
			}

			effects.Add(await SyncAsync(force: true, cancellationToken).ConfigureAwait(false));
		}
		finally
		{
			_gate.Release();
		}

		foreach (PendingEffects pending in effects)
		{
			Dispatch(pending);
		}

		return _watched.FirstOrDefault(item => item.PlanId == planId)
			?? throw new InvalidOperationException("The service did not list the followed journey.");
	}

	public Task RefreshAsync(CancellationToken cancellationToken = default) =>
		RefreshCoreAsync(force: true, cancellationToken);

	/// <summary>The periodic refresh of an open page: trips always, clock and plan list when their interval is up.</summary>
	public Task PollAsync(CancellationToken cancellationToken = default) =>
		RefreshCoreAsync(force: false, cancellationToken);

	private Task RefreshCoreAsync(bool force, CancellationToken cancellationToken) =>
		RunAsync(
			async () =>
			{
				if (!await _api.HasAccountAsync(cancellationToken).ConfigureAwait(false)) return Recompute();

				return await SyncAsync(force, cancellationToken).ConfigureAwait(false);
			},
			cancellationToken);

	public Task SetActiveAsync(string planId, bool active, CancellationToken cancellationToken = default)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(planId);

		return ApplyThenSendAsync(planId, active ? TrackingActions.Resume : TrackingActions.Pause, cancellationToken);
	}

	/// <summary>
	/// Pause, resume and stop count on the device at once, also without a network; the service is told right after, or with
	/// the next sync that reaches it (see <see cref="SendUnsentAsync"/>).
	/// </summary>
	private async Task ApplyThenSendAsync(string planId, string action, CancellationToken cancellationToken)
	{
		CancelPeriodicSync();

		await RunAsync(
			() =>
			{
				Unsent[planId] = action;
				KeepUnsent();

				if (action == TrackingActions.Stop) Forget(planId);
				else if (_entries.TryGetValue(planId, out WatchEntry? entry))
				{
					entry.Info = entry.Info with { Deactivated = action == TrackingActions.Pause };
				}

				return Task.FromResult(Recompute());
			},
			cancellationToken).ConfigureAwait(false);

		await RunAsync(
			async () =>
			{
				// A notification action can arrive in a fresh process whose cache is still empty: the sync fills it.
				await SendUnsentAsync(cancellationToken).ConfigureAwait(false);

				// Out of reach: what was done stands, the next sync goes on.
				return Unsent.Count > 0 ? Recompute() : await SyncAsync(force: true, cancellationToken).ConfigureAwait(false);
			},
			cancellationToken).ConfigureAwait(false);
	}

	public Task SetOptionsAsync(string planId, WatchOptions options, CancellationToken cancellationToken = default)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(planId);

		return RunAsync(
			async () =>
			{
				if (!_entries.TryGetValue(planId, out WatchEntry? entry)) return Recompute();

				SchutzengelOptions updated = entry.Info.Options.With(options);

				using JsonDocument response =
					await _api.SetOptionsAsync(planId, updated, cancellationToken).ConfigureAwait(false);

				entry.Info = entry.Info with { Options = updated };

				return await SyncAsync(force: true, cancellationToken).ConfigureAwait(false);
			},
			cancellationToken);
	}

	public Task DeleteAsync(string planId, CancellationToken cancellationToken = default)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(planId);

		return ApplyThenSendAsync(planId, TrackingActions.Stop, cancellationToken);
	}

	public Task DeleteAllAsync(CancellationToken cancellationToken = default) =>
		RunAsync(
			async () =>
			{
				if (await _api.HasAccountAsync(cancellationToken).ConfigureAwait(false))
				{
					using JsonDocument response =
						await _api.DeleteAllPlansAsync(cancellationToken).ConfigureAwait(false);
				}

				Unsent.Clear();
				KeepUnsent();

				foreach (string planId in _entries.Keys.ToList())
				{
					Forget(planId);
				}

				return Recompute();
			},
			cancellationToken);

	/// <summary>Entry point for the actions of the live presentation (buttons, swipe).</summary>
	public Task HandleActionAsync(string action, string planId)
	{
		return action switch
		{
			TrackingActions.Pause => SetActiveAsync(planId, false),
			TrackingActions.Resume => SetActiveAsync(planId, true),
			TrackingActions.Stop => DeleteAsync(planId),
			TrackingActions.Replan => RecoverAsync(planId),
			TrackingActions.Dismissed =>
				RunAsync(
					() =>
					{
						if (_entries.TryGetValue(planId, out WatchEntry? entry))
						{
							_dismissed[planId] = StateKey(entry);
						}

						// A full recomputation, not empty effects: empty effects say "nothing to
						// monitor" and would stop the keep-alive while the journey is still under way.
						return Task.FromResult(Recompute());
					},
					CancellationToken.None),
			_ => Task.CompletedTask
		};
	}

	/// <summary>Called when the app comes to the foreground: refreshes and resumes monitoring.</summary>
	public async Task ResumeAsync(CancellationToken cancellationToken = default)
	{
		bool stoppedBySystem;

		lock (_runtimeGate)
		{
			stoppedBySystem = _serviceStoppedBySystem;
			_serviceStoppedBySystem = false;
		}

		// The system may have taken the live presentation with the service: the next pass shows it again.
		if (stoppedBySystem) _showAgain = true;

		// Every return to the app resumes (switching apps back and forth too): within a minute of a full sync the clock and
		// the plan list are known, the trips are enough - the forced pass asked all of it again each time.
		await LookAsync(stoppedBySystem || DateTimeOffset.UtcNow - _planListSyncedAt >= TimeSpan.FromMinutes(1), cancellationToken).ConfigureAwait(false);
	}

	/// <summary>A moment of a journey has come, or its start is near.</summary>
	public Task WokenAsync() => LookAsync(_planListSyncedAt == DateTimeOffset.MinValue, CancellationToken.None);

	private async Task LookAsync(bool anew, CancellationToken cancellationToken)
	{
		try
		{
			await RefreshCoreAsync(anew, cancellationToken).ConfigureAwait(false);
		}
		catch (Exception ex) when (ex is not OperationCanceledException)
		{
			DiagnosticLog.Write($"[SCHUTZENGEL] Resume refresh failed: {ex.Message}");

			// Offline is not fatal: the cached watchlist keeps counting on the local clock.
			await RunAsync(() => Task.FromResult(Recompute()), CancellationToken.None).ConfigureAwait(false);
		}
	}

	/// <summary>The platform ended the keep-alive; monitoring resumes with the app.</summary>
	public void ServiceStopped()
	{
		lock (_runtimeGate)
		{
			// Only a stop the tracker did not ask for (its own Release clears _serviceRunning first).
			_serviceStoppedBySystem |= _serviceRunning;
			_serviceRunning = false;
		}
	}

	// ----- Recovery search of a missed connection -----

	/// <summary>
	/// "Find alternatives" for a followed journey whose connection is endangered or lost: the planner is filled
	/// from the interchange stop where the connection broke (the risk station), or the stored start, or where the
	/// passenger is; the destination is the stored one, or the journey's destination name. Everything is quiet and
	/// logged - one fallback that fails never blocks the next. Without a destination there is nothing to search
	/// for: the overview opens instead.
	/// </summary>
	private async Task RecoverAsync(string planId)
	{
		try
		{
			string? riskStation = null;
			int rides = 0;
			string? destinationName = null;

			// The finished copy, not the gate: running requests hold that for up to 20 seconds each. Only a process that
			// the tap has just started waits for its first pass.
			if (_planListSyncedAt == DateTimeOffset.MinValue)
			{
				await _gate.WaitAsync().ConfigureAwait(false);
				_gate.Release();
			}

			if (_timelines.TryGetValue(planId, out TripTimeline? timeline)) (riskStation, rides) = timeline.RecoveryPoint(timeline.Calculate(Now));

			destinationName = _watched.FirstOrDefault(item => item.PlanId == planId)?.Destination;

			FollowedEndpoint? endpoints = FollowedEndpoints.Find(planId);

			Location? from =
				await ResolveStopAsync(riskStation).ConfigureAwait(false);

			// From the start again: every stopover lies ahead.
			if (from is null) rides = 0;

			from ??= endpoints?.From ?? await (_planner?.NearMeAsync() ?? Task.FromResult<Location?>(null)).ConfigureAwait(false);

			// The destination of the whole journey, not of the part that broke: a journey joined at its stopovers
			// is followed as one plan per part.
			Location? to = endpoints?.Destination ?? await ResolveStopAsync(destinationName).ConfigureAwait(false);

			if (to is null || _planner is null)
			{
				DiagnosticLog.Write($"[SCHUTZENGEL] Recovery of plan {planId} without a destination: opening the overview instead");

				_navigator?.Request(planId);

				if (_navigator is { } navigator)
				{
					await navigator.DeliverAsync().ConfigureAwait(false);
				}

				return;
			}

			// The stopovers that were asked for and still lie ahead go into the new search, with their stays; one
			// that is the new start or the destination is none.
			Stopover[] ahead =
				[.. (endpoints?.StopoversAfter(rides) ?? []).Where(stop => !SamePlace(stop.Place, from) && !SamePlace(stop.Place, to))];

			await PlannerLauncher.RecoverAsync(from, to, ahead).ConfigureAwait(false);

			DiagnosticLog.Write($"[SCHUTZENGEL] Recovery of plan {planId} started at {from?.Name ?? "?"} for {to.Name}, {ahead.Length} stopover(s) ahead");
		}
		catch (Exception ex) when (ex is not OperationCanceledException)
		{
			DiagnosticLog.Write($"[SCHUTZENGEL] Recovery search failed: {ex.Message}");
		}
	}

	private static bool SamePlace(Location place, Location? other) =>
		other is not null && LegAlternatives.SameStop(place.ToStation(), other.ToStation());

	/// <summary>A stop by its name, the exact station first, then any station (the tolerant matching of the contract).</summary>
	private async Task<Location?> ResolveStopAsync(string? name)
	{
		if (_locations is null || string.IsNullOrWhiteSpace(name)) return null;

		try
		{
			IReadOnlyList<Location> found =
				await _locations.SearchAsync(name, RecoveryLookupTimeout, cancellationToken: CancellationToken.None).ConfigureAwait(false);

			return found.FirstOrDefault(stop => stop.IsStation && string.Equals(stop.Name, name, StringComparison.OrdinalIgnoreCase))
				?? found.FirstOrDefault(stop => stop.IsStation);
		}
		catch (Exception ex) when (ex is not OperationCanceledException)
		{
			DiagnosticLog.Write($"[SCHUTZENGEL] Looking up '{name}' for the recovery failed: {ex.Message}");

			return null;
		}
	}

	// ----- Plan creation -----

	private async Task<string> CreatePlanAsync(Journey journey, string? tripReference, CancellationToken cancellationToken)
	{
		if (_provider is not VvoJourneyProvider vvo)
		{
			throw new InvalidOperationException("Journey tracking requires the VVO journey provider.");
		}

		(VvoRoute Route, string? SessionId, VvoStatus? Status)? connection =
			await vvo.GetSchutzengelConnectionAsync(journey, cancellationToken).ConfigureAwait(false)
			?? throw new InvalidOperationException(
				"The selected connection is no longer offered by the timetable service.");

		System.Text.Json.Nodes.JsonObject rawData =
			SchutzengelRawDataTranslator.Translate(connection.Value.Route, journey,
				connection.Value.SessionId, connection.Value.Status);

		string plan =
			SchutzengelPlanTranslator.Serialize(
				journey,
				rawData,
				SchutzengelOptions.Default with
				{
					StartLeadSeconds = Math.Clamp(_defaultLeadMinutes?.Invoke() ?? 5, 1, 60) * 60
				},
				tripReference);

		using JsonDocument created =
			await _api.CreatePlanAsync(plan, cancellationToken).ConfigureAwait(false);

		return SchutzengelPlanList.ReadCreatedPlanId(created.RootElement)
			?? throw new InvalidOperationException("The service did not return a plan id.");
	}

	private async Task RequestNotificationPermissionAsync()
	{
		try
		{
			await _access.RequestAsync().ConfigureAwait(false);
		}
		catch (Exception ex)
		{
			// Tracking works without notifications; the overview page still shows everything.
			DiagnosticLog.Write($"[SCHUTZENGEL] Notification permission request failed: {ex.Message}");
		}
	}

	// ----- Live preference (kept across restarts) -----

	private const string PreferredLiveKey = "tracking.live_plan";

	private static string? LoadPreferredLive()
	{
		try
		{
			string value = Preferences.Default.Get(PreferredLiveKey, string.Empty);

			return value.Length == 0 ? null : value;
		}
		catch (Exception ex)
		{
			DiagnosticLog.Write($"[SCHUTZENGEL] Live preference unreadable: {ex.Message}");

			return null;
		}
	}

	private static void SavePreferredLive(string? planId)
	{
		try
		{
			if (planId is null)
			{
				Preferences.Default.Remove(PreferredLiveKey);
			}
			else
			{
				Preferences.Default.Set(PreferredLiveKey, planId);
			}
		}
		catch (Exception ex)
		{
			DiagnosticLog.Write($"[SCHUTZENGEL] Live preference not saved: {ex.Message}");
		}
	}

	// ----- Effects (always called without the gate) -----

	/// <summary>What each recompute decided, in that order: two passes at once must not show the older one last.</summary>
	private readonly System.Collections.Concurrent.ConcurrentQueue<PendingEffects> _presentable = new();

	private readonly Lock _presenting = new();

	private void Dispatch(PendingEffects effects)
	{
		lock (_presenting)
		{
			while (_presentable.TryDequeue(out PendingEffects? next))
			{
				foreach (string planId in next.Forgotten)
				{
					Guarded(() => _surface.ClearAlerts(planId));
				}

				foreach (Action action in next.Actions)
				{
					Guarded(action);
				}

				UpdateRuntime(next.ShouldRun);
			}
		}

		foreach (JourneyTrackingEvent trackingEvent in effects.Events)
		{
			_events.Publish(trackingEvent);
		}

		if (effects.WatchlistChanged)
		{
			Guarded(() => WatchedChanged?.Invoke(this, EventArgs.Empty));
		}
	}

	private static void Guarded(Action action)
	{
		try
		{
			action();
		}
		catch (Exception ex) { DiagnosticLog.Write($"[SCHUTZENGEL] Effect failed: {ex}"); }
	}

	// ----- Types -----

	/// <summary>Cached knowledge about one plan of the account.</summary>
	private sealed class WatchEntry(SchutzengelPlanInfo info)
	{
		public SchutzengelPlanInfo Info { get; set; } = info;

		public SchutzengelRawSummary? Summary { get; set; }

		public bool SummaryLoaded { get; set; }

		public string? TripId { get; set; }

		public TripTimeline? Timeline { get; set; }

		/// <summary>The walks at both ends of the journey (kept on the device, the service does not know them).</summary>
		public TripWalks? Walks { get; set; }

		public bool WalksLoaded { get; set; }

		public List<SchutzengelNotice> Notices { get; set; } = [];

		public int NoticeCount { get; set; }

		public bool NoticesLoaded { get; set; }

		public bool NoticesSeeded { get; set; }

		public HashSet<string> AlertedNotices { get; } = new(StringComparer.Ordinal);

		/// <summary>The endangered changes already told, by episode (-1: known from a notice only) and whether as missed.</summary>
		public HashSet<(int Episode, bool Missed)> AlertedRisks { get; } = [];

		/// <summary>The last answer of the service about this trip, in service time.</summary>
		public DateTimeOffset? AnsweredAt { get; set; }

		public TripSnapshot Snapshot { get; set; } = TripSnapshot.Empty;

		public WatchStatus Status { get; set; } = WatchStatus.Planned;

		public TrackingPhase Phase { get; set; } = TrackingPhase.Planned;

		public bool Seen { get; set; }

		public WatchStatus LastStatus { get; set; }

		public TrackingPhase LastPhase { get; set; }

		public int LastEpisode { get; set; } = -1;

		/// <summary>Followed when its start alert was already due: a surface that plans alerts reminds shortly before the start.</summary>
		public bool JoinedLate { get; set; }

		/// <summary>The start alert was taken away because the journey is under way.</summary>
		public bool StartAlertCleared { get; set; }

		/// <summary>When each start and get-off alert of this trip is due or was given; null: not read yet (see AlertsOf).</summary>
		public Dictionary<int, DateTimeOffset>? AlertsAt { get; set; }

		/// <summary>The ride up to which the get-off alarms of the rides before have been taken away.</summary>
		public int GetOffCleared { get; set; }

		/// <summary>An answer fetched after the journey's end has confirmed that it is over.</summary>
		public bool EndConfirmed { get; set; }
	}

	private sealed class PendingEffects
	{
		public List<Action> Actions { get; } = [];

		public List<JourneyTrackingEvent> Events { get; } = [];

		public List<string> Forgotten { get; set; } = [];

		public bool WatchlistChanged { get; set; }

		public bool ShouldRun { get; set; }
	}
}
