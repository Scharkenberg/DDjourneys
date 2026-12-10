using DDjourneys.Core.Api;
using DDjourneys.Core.Diagnostics;
using System.Globalization;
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
using DDjourneys.Localization;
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
	private static readonly TimeSpan RenderInterval = TimeSpan.FromSeconds(10);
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
	/// Without push messages the app has to be running (as foreground service) to notice a start.
	/// </summary>
	private static readonly TimeSpan MonitorWindow = TimeSpan.FromHours(2);

	/// <summary>A "connection endangered" notice only marks the journey while it is recent.</summary>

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
	private string? _liveKey;

	// The user's choice for the live presentation (null: automatic) and what it shows right now.
	private volatile string? _preferredLive = LoadPreferredLive();
	private volatile string? _livePlanId;

	// Immutable copy of the cached trips for readers outside the gate (GetTrip).
	private volatile Dictionary<string, TripTimeline> _timelines =
		new(StringComparer.Ordinal);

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

	public SchutzengelJourneyTracker(
		IJourneyProvider journeyProvider,
		TrackingCallbackBridge bridge,
		ILiveJourneySurface surface,
		ITrackingRuntime runtime,
		INotificationAccess access,
		HttpClient? http = null,
		Func<int>? defaultLeadMinutes = null,
		LocationService? locations = null,
		PlannerLauncher? planner = null,
		TrackedJourneyNavigator? navigator = null,
		NetworkService? network = null,
		ProviderRegistry? providers = null,
		Func<int>? getOffLeadMinutes = null,
		Func<bool>? getOffAlarmSound = null)
	{
		_defaultLeadMinutes = defaultLeadMinutes;
		_getOffLeadMinutes = getOffLeadMinutes;
		_getOffAlarmSound = getOffAlarmSound;
		_locations = locations;
		_planner = planner;
		_navigator = navigator;
		_network = network;
		_providers = providers;
		_provider = journeyProvider ?? throw new ArgumentNullException(nameof(journeyProvider));
		_bridge = bridge ?? throw new ArgumentNullException(nameof(bridge));
		_surface = surface ?? throw new ArgumentNullException(nameof(surface));
		_runtime = runtime ?? throw new ArgumentNullException(nameof(runtime));
		_access = access ?? throw new ArgumentNullException(nameof(access));

		// A client this class created is also this class's to dispose.
		_ownedHttp = http is null ? new HttpClient(ApiClient.CreateHandler(), disposeHandler: true) : null;

		_api =
			new SchutzengelApi(
				http ?? _ownedHttp!,
				SchutzengelTokenStore.GetAsync,
				SchutzengelTokenStore.SetAsync,
				SchutzengelTokenStore.RemoveToken);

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
		ArgumentNullException.ThrowIfNull(journey);

		// A journey joined from parts is followed when every part is: its state is the first part's.
		if (journey.Parts is { Count: > 1 } parts)
		{
			WatchedJourney?[] found = [.. parts.Select(Find)];

			return found.All(item => item is not null)
				? found[0]
				: null;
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

	public async Task<WatchedJourney> FollowAsync(
		Journey journey,
		string? replacesPlanId = null,
		CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(journey);

		// A journey joined from parts (through a stop-over no provider could plan in one piece): each part is a
		// journey of the provider with its own route, and each is followed; the first one stands for the whole.
		if (journey.Parts is { Count: > 1 } parts)
		{
			WatchedJourney? first = null;

			foreach (Journey part in parts)
			{
				WatchedJourney followed =
					await FollowAsync(
						part,
						first is null ? replacesPlanId : null,
						cancellationToken)
					.ConfigureAwait(false);

				first ??= followed;
			}

			return first!;
		}

		await RequestNotificationPermissionAsync().ConfigureAwait(false);

		string? key = JourneyFingerprint.Of(journey);
		string planId;

		var effects = new List<PendingEffects>(2);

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

				planId = await CreatePlanAsync(journey, tripReference, cancellationToken).ConfigureAwait(false);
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
				if (!await _api.HasAccountAsync(cancellationToken).ConfigureAwait(false))
				{
					return Recompute();
				}

				return await SyncAsync(force, cancellationToken).ConfigureAwait(false);
			},
			cancellationToken);

	public Task SetActiveAsync(string planId, bool active, CancellationToken cancellationToken = default)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(planId);

		return RunAsync(
			async () =>
			{
				// A notification action can arrive in a fresh process whose cache is still empty.
				using JsonDocument response =
					active
						? await _api.ActivateAsync(planId, cancellationToken).ConfigureAwait(false)
						: await _api.DeactivateAsync(planId, cancellationToken).ConfigureAwait(false);

				if (_entries.TryGetValue(planId, out WatchEntry? entry))
				{
					entry.Info = entry.Info with { Deactivated = !active };
				}

				return await SyncAsync(force: true, cancellationToken).ConfigureAwait(false);
			},
			cancellationToken);
	}

	public Task SetOptionsAsync(string planId, WatchOptions options, CancellationToken cancellationToken = default)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(planId);
		ArgumentNullException.ThrowIfNull(options);

		return RunAsync(
			async () =>
			{
				if (!_entries.TryGetValue(planId, out WatchEntry? entry))
				{
					return Recompute();
				}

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

		return RunAsync(
			async () =>
			{
				using JsonDocument response =
					await _api.DeletePlanAsync(planId, cancellationToken).ConfigureAwait(false);

				Forget(planId);

				return Recompute();
			},
			cancellationToken);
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
		lock (_runtimeGate)
		{
			_serviceStoppedBySystem = false;
		}

		try
		{
			await RefreshAsync(cancellationToken).ConfigureAwait(false);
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
			string? destinationName = null;

			await _gate.WaitAsync().ConfigureAwait(false);

			try
			{
				if (_entries.TryGetValue(planId, out WatchEntry? entry))
				{
					riskStation = entry.Snapshot.Risk?.Station;
					destinationName = entry.Summary?.Destination;
				}
			}
			finally
			{
				_gate.Release();
			}

			FollowedEndpoint? endpoints = FollowedEndpoints.Find(planId);

			Location? from =
				await ResolveStopAsync(riskStation).ConfigureAwait(false)
				?? endpoints?.From
				?? await (_planner?.NearMeAsync() ?? Task.FromResult<Location?>(null)).ConfigureAwait(false);

			Location? to =
				endpoints?.To
				?? await ResolveStopAsync(destinationName).ConfigureAwait(false);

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

			await PlannerLauncher.RecoverAsync(from, to, endpoints?.Via).ConfigureAwait(false);

			DiagnosticLog.Write($"[SCHUTZENGEL] Recovery of plan {planId} started at {from?.Name ?? "?"}");
		}
		catch (Exception ex) when (ex is not OperationCanceledException)
		{
			DiagnosticLog.Write($"[SCHUTZENGEL] Recovery search failed: {ex.Message}");
		}
	}

	/// <summary>A stop by its name, the exact station first, then any station (the tolerant matching of the contract).</summary>
	private async Task<Location?> ResolveStopAsync(string? name)
	{
		if (_locations is null || string.IsNullOrWhiteSpace(name))
		{
			return null;
		}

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
			SchutzengelRawDataTranslator.Translate(
				connection.Value.Route,
				journey,
				connection.Value.SessionId,
				connection.Value.Status);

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
				})
				.ConfigureAwait(false);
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
		if (_network is null || _providers is null)
		{
			return;
		}

		DateTimeOffset now = DateTimeOffset.UtcNow;

		if (now - _watchedLinesCheckedAt < WatchedLinesInterval)
		{
			return;
		}

		string? planId = _livePlanId;

		if (planId is not { Length: > 0 }
			|| !_entries.TryGetValue(planId, out WatchEntry? entry)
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
						_trackedDisruptions[planId] = string.Format(
							CultureInfo.CurrentCulture,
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
				!_lastListed.TryGetValue(vanished, out DateTimeOffset seen)
				|| localNow - seen >= VanishGrace;

			if (missing >= MissingPlanConfirmations
				&& listedLongAgo)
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

		foreach (SchutzengelPlanInfo plan in plans)
		{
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
		if (entry.SummaryLoaded)
		{
			return;
		}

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

		if (info.Deactivated
			|| info.ActiveTripId is not { Length: > 0 } tripId)
		{
			return;
		}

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
			entry.AlertedNotices = 0;
			entry.LastEpisode = -1;
			entry.GetOffAlertedEpisode = -1;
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
					entry.Timeline = timeline;
				}
			}

			// This answer is as fresh as it gets: an end in the past is now the service's word, not a guess.
			entry.EndConfirmed = entry.Timeline?.End is { } confirmed && confirmed < Now;

			version = entry.Timeline?.DataVersion?.ToString(CultureInfo.InvariantCulture);
			count = version is null ? null : entry.NoticeCount;

			using SchutzengelResponse notices =
				await _api.FetchNotificationsAsync(tripId, version, count, cancellationToken).ConfigureAwait(false);

			if (notices.StatusCode != HttpStatusCode.NoContent
				&& notices.Root.ValueKind == JsonValueKind.Array)
			{
				entry.Notices = [.. SchutzengelNotices.Parse(notices.Root)];
				entry.NoticeCount = notices.Root.GetArrayLength();
				entry.NoticesLoaded = true;
			}
			else if (notices.StatusCode == HttpStatusCode.NoContent)
			{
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

	// ----- Derived state -----

	/// <summary>Recomputes every entry from the cache and the clock and collects what has to happen.</summary>
	private PendingEffects Recompute()
	{
		DateTimeOffset now = Now;
		TrackingStrings strings = LocalizationService.Current.CurrentStrings.Tracking;

		var effects = new PendingEffects();
		var views = new List<WatchedJourney>(_entries.Count);

		// Journeys that may own the live presentation: under way first, then those about to start,
		// each by departure. The first one is the automatic choice.
		var underway = new List<(WatchEntry Entry, WatchedJourney View)>();
		var upcoming = new List<WatchedJourney>();
		bool run = false;

		// The reference client lists a plan only while no other plan replaces it (trip_reference); finished
		// plans always stay in the history.
		// A plan counts as replaced only by ANOTHER plan that names its trip, never by itself.
		var replacedBy = new Dictionary<string, List<string>>(StringComparer.Ordinal);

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
				&& departure - entry.Info.Options.StartLead - MonitorWindow <= now)
			{
				run = true;
				upcoming.Add(view);
			}
		}

		underway.Sort((left, right) => Before(left.View.Departure, right.View.Departure) ? -1 : Before(right.View.Departure, left.View.Departure) ? 1 : 0);
		upcoming.Sort((left, right) => Before(left.Departure, right.Departure) ? -1 : Before(right.Departure, left.Departure) ? 1 : 0);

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

		_timelines =
			_entries
				.Where(item => item.Value.Timeline is not null)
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

	private const int UnconfirmedArrivalGraceMinutes = 30;

	/// <summary>
	/// A connection-risk notice about a change the provider ensures. The guarantee is authoritative (the next vehicle
	/// waits); the service's notice only sees the clock. Such a notice is neither shown nor alerted.
	/// </summary>
	private static bool IsOutrankedByGuarantee(WatchEntry entry, SchutzengelNotice notice)
	{
		if (notice.Severity != SchutzengelNoticeSeverity.ConnectionRisk)
		{
			return false;
		}

		if (entry.Timeline?.CoversEnsuredChange(notice.Text) == true)
		{
			return true;
		}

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
		string.Create(
			CultureInfo.InvariantCulture,
			$"{notice.Time?.ToUnixTimeMilliseconds()}|{notice.Text}");

	private const string DismissedNoticePrefix = "tracking.dismissed_notice.";

	private string? DismissedNoticeKey(string planId)
	{
		if (_dismissedNotices.TryGetValue(planId, out string? key))
		{
			return key;
		}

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
				if (_entries.TryGetValue(planId, out WatchEntry? entry)
					&& entry.Notices.Count > 0)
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
			? new TripWalks(
				walk.LeadSeconds, walk.From, walk.FromLatitude, walk.FromLongitude,
				walk.TrailSeconds, walk.To, walk.ToLatitude, walk.ToLongitude)
			: null;

	private WatchedJourney Evaluate(
		WatchEntry entry,
		DateTimeOffset now,
		TrackingStrings strings,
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
				now).IsVisible
				&& !IsBoardingDone(entry, newest, snapshot)
				? newest
				: null;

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
		else if (status == WatchStatus.Recent)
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
			[.. entry.Notices
				.OrderByDescending(item => item.Time ?? DateTimeOffset.MinValue)
				.Select(item => new WatchedNotice(item.Time, item.Text, item.Severity != SchutzengelNoticeSeverity.Information))]);
	}

	private void RaiseTransitions(
		WatchEntry entry,
		WatchStatus status,
		TrackingPhase phase,
		TripSnapshot snapshot,
		SchutzengelNotice? latest,
		DateTimeOffset? start,
		DateTimeOffset now,
		TrackingStrings strings,
		PendingEffects effects)
	{
		string planId = entry.Info.PlanId;
		SchutzengelOptions options = entry.Info.Options;
		bool alertable = status is WatchStatus.Planned or WatchStatus.Active;
		bool problemAlerted = false;

		LiveJourneyState State(string? message) =>
			new(
				planId,
				phase,
				snapshot.LegIndex,
				snapshot.LegCount,
				snapshot.PlannedArrival,
				snapshot.Arrival,
				message,
				now);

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
					if (IsOutrankedByGuarantee(entry, notice))
					{
						continue;
					}

					bool problem = notice.Severity != SchutzengelNoticeSeverity.Information;

					if (!alertable || !(problem ? options.Problem : options.Change))
					{
						continue;
					}

					problemAlerted |= problem;

					effects.Actions.Add(
						() => _surface.ShowAlert(
							new JourneyAlert(
							planId,
							problem ? JourneyAlertKind.Problem : JourneyAlertKind.Change,
							problem ? strings.NotifProblemAlertTitle : strings.NotifChangeAlertTitle,
							notice.Text)));
				}

				entry.AlertedNotices = entry.Notices.Count;
			}
		}

		if (!entry.Seen)
		{
			return;
		}

		if (entry.LastStatus == WatchStatus.Planned && status == WatchStatus.Active)
		{
			if (options.StartActive)
			{
				string text =
					string.Format(
						CultureInfo.CurrentCulture,
						strings.NotifStartAlertText,
						entry.Summary?.Origin ?? snapshot.Origin,
						entry.Summary?.Destination ?? snapshot.Destination,
						DDjourneys.Support.Format.TimeOrDash(start));

				effects.Actions.Add(
					() => _surface.ShowAlert(
						new JourneyAlert(
						planId,
						JourneyAlertKind.Start,
						strings.NotifStartAlertTitle,
						text)));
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
			&& GetOffAlarm.Due(
				end.Effective,
				GetOffAlarm.Lead(_getOffLeadMinutes?.Invoke() ?? GetOffAlarm.DefaultLead),
				now)
			&& entry.GetOffAlertedEpisode != snapshot.EpisodeIndex)
		{
			entry.GetOffAlertedEpisode = snapshot.EpisodeIndex;

			string alighting =
				string.Format(
					CultureInfo.CurrentCulture,
					strings.NotifGetOff,
					end.Name,
					DDjourneys.Support.Format.TimeOrDash(end.Effective));

			bool gentle =
				_getOffAlarmSound is { } sound
					? !sound()
					: false;

			effects.Actions.Add(
				() => _surface.ShowAlert(
					new JourneyAlert(
					planId,
					JourneyAlertKind.GetOff,
					strings.NotifGetOffAlertTitle,
					alighting,
					gentle)));
		}

		if (phase == entry.LastPhase)
		{
			return;
		}

		switch (phase)
		{
			case TrackingPhase.AtRisk when alertable:
				{
					string text =
						snapshot.Risk is { } risk
							? string.Format(
								CultureInfo.CurrentCulture,
								risk.Missed ? strings.NotifMissedText : strings.NotifTightText,
								risk.Station)
							: latest?.Text ?? string.Empty;

					if (options.Problem && !problemAlerted)
					{
						effects.Actions.Add(
							() => _surface.ShowAlert(
								new JourneyAlert(
								planId,
								JourneyAlertKind.Problem,
								strings.NotifRiskTitle,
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
					string destination = entry.Summary?.Destination ?? snapshot.Destination ?? string.Empty;

					effects.Actions.Add(
						() => _surface.ShowAlert(
							new JourneyAlert(
							planId,
							JourneyAlertKind.Arrived,
							strings.NotifArrivedTitle,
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

	/// <summary>
	/// B5: the stops-to-go line of the ride under way ("3 stops to go · exit in about 4 min"), computed from the
	/// trip's own progress. Rides the render pass only - no fetch of its own, no second loop.
	/// </summary>
	private static string? StopsToGoText(
		WatchEntry focus,
		DateTimeOffset now,
		TrackingStrings strings)
	{
		TripSnapshot snapshot = focus.Snapshot;

		if (snapshot.Stage != TripStage.Riding
			|| snapshot.EpisodeIndex < 0
			|| focus.Timeline is not { } timeline
			|| snapshot.EpisodeIndex >= timeline.Episodes.Count)
		{
			return null;
		}

		TripEpisode episode = timeline.Episodes[snapshot.EpisodeIndex];

		if (episode.IsIndividual)
		{
			return null;
		}

		// The ride's own stops, ending with the get-off stop the plan says (allStations may stop earlier).
		List<RideCountdowns.StopVisit> visits =
			[.. episode.Stops
				.Select(stop => new RideCountdowns.StopVisit(stop.Name, stop.Effective))];

		if (visits.Count == 0
			|| !string.Equals(
				visits[^1].Name,
				episode.To.Name,
				StringComparison.OrdinalIgnoreCase))
		{
			visits.Add(new RideCountdowns.StopVisit(episode.To.Name, episode.To.Effective));
		}

		if (RideCountdowns.Of(visits, now) is not { } countdown)
		{
			return null;
		}

		CultureInfo culture = CultureInfo.CurrentCulture;

		string stops =
			countdown.Stops == 1
					? strings.NotifOneStopToGo
					: string.Format(culture, strings.NotifStopsToGo, countdown.Stops);

		if (countdown.ExitIn is not { } exit)
		{
			return stops;
		}

		int minutes = Math.Max(0, (int)Math.Round(exit.TotalMinutes));

		return $"{stops} · {string.Format(culture, strings.NotifExitIn, minutes)}";
	}

	/// <summary>Decides what the single live presentation shows (or that it should go away).</summary>
	private void ScheduleLiveNotification(
		WatchEntry? focus,
		WatchedJourney? focusView,
		WatchedJourney? waiting,
		WatchedJourney? paused,
		bool run,
		DateTimeOffset now,
		TrackingStrings strings,
		PendingEffects effects)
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
					StopsToGoText(focus, now, strings));
		}
		else if (run)
		{
			content =
				waiting is not null
					? SchutzengelLiveContent.Waiting(waiting, strings)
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
			content is { PlanId.Length: > 0, Phase: not TrackingPhase.Paused }
				? content.PlanId
				: null;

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

		if (key == _liveKey)
		{
			return;
		}

		_liveKey = key;

		effects.Actions.Add(() => _surface.Show(content));
	}

	/// <summary>
	/// The paused journey a surface keeps in view when nothing else is shown: the preferred one, else the
	/// one departing first. Long-finished journeys are not worth a notification.
	/// </summary>
	private WatchedJourney? ChoosePaused(
		IReadOnlyList<WatchedJourney> views,
		WatchEntry? focus,
		WatchedJourney? waiting,
		bool run,
		DateTimeOffset now)
	{
		if (focus is not null || waiting is not null || run || !_surface.ShowsPaused)
		{
			return null;
		}

		List<WatchedJourney> candidates =
			[.. views.Where(
				view => view.Status == WatchStatus.Deactivated
					&& (view.Arrival is not { } arrival || arrival > now - TimeSpan.FromHours(6)))];

		return candidates.FirstOrDefault(view => view.PlanId == _preferredLive)
			?? candidates.OrderBy(view => view.Departure ?? DateTimeOffset.MaxValue).FirstOrDefault();
	}

	private static string StateKey(WatchEntry entry) =>
		$"{entry.Phase}|{entry.Snapshot.EpisodeIndex}";

	private static bool Before(DateTimeOffset? left, DateTimeOffset? right) =>
		(left ?? DateTimeOffset.MaxValue) < (right ?? DateTimeOffset.MaxValue);

	private static int CompareViews(WatchedJourney left, WatchedJourney right)
	{
		int byStatus = Rank(left.Status).CompareTo(Rank(right.Status));

		if (byStatus != 0)
		{
			return byStatus;
		}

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
		if (left.Count != right.Count)
		{
			return false;
		}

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

			if (!same)
			{
				return false;
			}
		}

		return true;
	}

	// ----- Effects (always called without the gate) -----

	private void Dispatch(PendingEffects effects)
	{
		foreach (string planId in effects.Forgotten)
		{
			Guarded(() => _surface.ClearAlerts(planId));
		}

		foreach (Action action in effects.Actions)
		{
			Guarded(action);
		}

		foreach (JourneyTrackingEvent trackingEvent in effects.Events)
		{
			_events.Publish(trackingEvent);
		}

		UpdateRuntime(effects.ShouldRun);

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
		catch (Exception ex)
		{
			DiagnosticLog.Write($"[SCHUTZENGEL] Effect failed: {ex}");
		}
	}

	// ----- Runtime: polling loop and foreground service -----

	private void UpdateRuntime(bool run)
	{
		lock (_runtimeGate)
		{
			if (_disposed)
			{
				return;
			}

			_runWanted = run;

			if (run)
			{
				if (!_serviceRunning && !_serviceStoppedBySystem)
				{
					_serviceRunning = _runtime.TryKeepAlive();
				}

				if (_loop is null)
				{
					var cancellation = new CancellationTokenSource();
					CancellationToken token = cancellation.Token;

					_loopCancellation = cancellation;
					_loop = Task.Run(() => LoopAsync(cancellation, token));
				}

				return;
			}

			_serviceStoppedBySystem = false;

			if (_serviceRunning)
			{
				_serviceRunning = false;
				_runtime.Release();
			}
		}
	}

	private async Task LoopAsync(CancellationTokenSource own, CancellationToken cancellationToken)
	{
		DateTimeOffset nextSync = DateTimeOffset.MinValue;

		try
		{
			while (!cancellationToken.IsCancellationRequested)
			{
				PendingEffects effects;

				await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);

				try
				{
					DateTimeOffset local = DateTimeOffset.UtcNow;

					if (local >= nextSync)
					{
						nextSync = local + SyncInterval;

						try
						{
							effects = await SyncAsync(force: false, cancellationToken).ConfigureAwait(false);
						}
						catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
						{
							// Offline, service trouble or a request that ran into its time limit (a cancellation
							// that is not the loop's own): keep counting on the local clock.
							DiagnosticLog.Write($"[SCHUTZENGEL] Sync failed: {ex.Message}");

							effects = Recompute();
						}
					}
					else
					{
						effects = Recompute();
					}
				}
				finally
				{
					_gate.Release();
				}

				Dispatch(effects);

				lock (_runtimeGate)
				{
					if (!_runWanted)
					{
						// Given up under the same lock that decides to start a loop: a start asked for from now
						// on finds no loop and makes a new one.
						Leave(own);

						return;
					}
				}

				await Task.Delay(RenderInterval, cancellationToken).ConfigureAwait(false);
			}
		}
		catch (OperationCanceledException)
		{
		}
		catch (Exception ex)
		{
			DiagnosticLog.Write($"[SCHUTZENGEL] Polling loop ended: {ex}");
		}
		finally
		{
			lock (_runtimeGate)
			{
				Leave(own);
			}

			own.Dispose();
		}
	}

	/// <summary>Frees the loop slot if this loop still holds it (call under <see cref="_runtimeGate"/>).</summary>
	private void Leave(CancellationTokenSource own)
	{
		if (ReferenceEquals(_loopCancellation, own))
		{
			_loop = null;
			_loopCancellation = null;
		}
	}

	/// <summary>
	/// Ends monitoring: detaches from the bridge, stops the polling loop and the foreground
	/// service, completes every event subscription and releases an owned HTTP client. Idempotent.
	/// The loop observes the cancellation on its own; the gate is deliberately not disposed so it
	/// can finish an iteration that is already running.
	/// </summary>
	public void Dispose()
	{
		CancellationTokenSource? cancellation;
		bool stopService;

		lock (_runtimeGate)
		{
			if (_disposed)
			{
				return;
			}

			_disposed = true;
			_runWanted = false;
			cancellation = _loopCancellation;
			stopService = _serviceRunning;
			_serviceRunning = false;
		}

		_bridge.Detach(this);

		try
		{
			// The loop's finally block disposes the source afterwards.
			cancellation?.Cancel();
		}
		catch (ObjectDisposedException)
		{
		}

		if (stopService)
		{
			Guarded(_runtime.Release);
		}

		_events.Dispose();
		_ownedHttp?.Dispose();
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

		public int AlertedNotices { get; set; }

		public TripSnapshot Snapshot { get; set; } = TripSnapshot.Empty;

		public WatchStatus Status { get; set; } = WatchStatus.Planned;

		public TrackingPhase Phase { get; set; } = TrackingPhase.Planned;

		public bool Seen { get; set; }

		public WatchStatus LastStatus { get; set; }

		public TrackingPhase LastPhase { get; set; }

		public int LastEpisode { get; set; } = -1;

		/// <summary>B5: the ride the get-off alarm has already rung for (once per ride).</summary>
		public int GetOffAlertedEpisode { get; set; } = -1;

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
