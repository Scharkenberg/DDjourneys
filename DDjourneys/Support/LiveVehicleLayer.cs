using System.Collections.Concurrent;
using DDjourneys.Core.Diagnostics;
using DDjourneys.Core.Mapping;
using DDjourneys.Core.Models;
using DDjourneys.Core.Services;
using Location = DDjourneys.Core.Models.Location;

namespace DDjourneys.Support;

/// <summary>
/// The vehicles layer of the explore map: it rides the one shared stream (the hub) and publishes, on the
/// page's tick, only the "vehicles" layer - the per-layer bridge leaves every other layer alone, which is
/// the point of it. While the switch is on it stays subscribed even below the publishing zoom. When the stream
/// says nothing, the vehicles around are shown by their times (<see cref="AreaEstimates"/>).
/// </summary>
public sealed partial class LiveVehicleLayer(VehicleStreamHub hub, AreaEstimates area) : IDisposable
{
	private const string IdPrefix = "v:";

	/// <summary>A position older than this is no longer where the vehicle is.</summary>
	private static readonly TimeSpan MaxAge = TimeSpan.FromSeconds(90);

	/// <summary>Below this zoom a full-vehicle map is noise; the subscription stays, the publish waits.</summary>
	public const double MinZoom = 13;

	/// <summary>From here on a view has few enough lines to ask for their times.</summary>
	private const double EstimateZoom = 14;

	/// <summary>How long a stream that opens may take to its first position before the times stand in.</summary>
	private static readonly TimeSpan Patience = TimeSpan.FromSeconds(8);

	/// <summary>A map that is being moved is asked for at most so often.</summary>
	private static readonly TimeSpan Settled = TimeSpan.FromSeconds(5);

	private readonly VehicleStreamHub _hub = hub;
	private readonly ConcurrentDictionary<string, LiveVehicle> _latest = new(StringComparer.Ordinal);
	private VehicleStreamSubscription? _subscription;
	private Dictionary<string, LiveVehicle> _estimated = [];
	private CancellationTokenSource? _asking;
	private MapViewport? _asked;
	private DateTimeOffset _askedAt;
	private DateTimeOffset _startedAt;
	private long _heard;
	private int? _lastSent;
	private volatile bool _dirty;
	private bool _disposed;

	/// <summary>Whether the layer is receiving positions right now.</summary>
	public bool IsRunning => _subscription is not null;

	/// <summary>Attach to the stream (again); nothing is cleared - the last positions may still be worth showing.</summary>
	public void Start()
	{
		if (_disposed || _subscription is not null) return;

		_startedAt = DateTimeOffset.UtcNow;
		_subscription = _hub.Subscribe();
		_ = PumpAsync(_subscription);
	}

	/// <summary>Detach from the stream; the positions that arrived stay until they age out.</summary>
	public void Pause()
	{
		_subscription?.Dispose();
		_subscription = null;
		_asking?.Cancel();
	}

	/// <summary>The switch was turned off, or the provider changed: forget everything, including what was sent.</summary>
	public void Reset()
	{
		_asking?.Cancel();
		_asked = null;
		_askedAt = default;
		_estimated = [];
		_latest.Clear();
		_lastSent = null;
		_dirty = false;
	}

	/// <summary>The theme changed: the next tick sends the same positions in the new colours.</summary>
	public void MarkDirty() => _dirty = true;

	/// <summary>The vehicle behind a marker id ("v:&lt;Key&gt;"), when it is still around.</summary>
	public bool TryGet(string markerId, out LiveVehicle vehicle)
	{
		if (markerId.StartsWith(IdPrefix, StringComparison.Ordinal) && markerId[IdPrefix.Length..] is var key
			&& (_latest.TryGetValue(key, out LiveVehicle? found) || _estimated.TryGetValue(key, out found)))
		{
			vehicle = found;

			return true;
		}

		vehicle = null!;

		return false;
	}

	/// <summary>Whether no vehicle has said anything for a while: the stream is down, or not up yet.</summary>
	private bool IsSilent(DateTimeOffset now) =>
		now.UtcTicks - Interlocked.Read(ref _heard) > MaxAge.Ticks && (_hub.State == VehicleStreamState.Degraded || now - _startedAt > Patience);

	/// <summary>
	/// The page's tick, for a provider whose times can be asked for: while the stream is silent, the vehicles of the view
	/// once a minute, or when the view has left the area they were asked for.
	/// </summary>
	public void Estimate(MapViewport? viewport, IReadOnlyCollection<Location> stops)
	{
		DateTimeOffset now = DateTimeOffset.UtcNow;

		if (_subscription is null || _asking is not null || viewport is not { Zoom: >= EstimateZoom } view || stops.Count == 0 || !IsSilent(now)) return;

		bool left = _asked is not { } asked || view.South < asked.South || view.North > asked.North || view.West < asked.West || view.East > asked.East;

		if (now - _askedAt < (left ? Settled : AreaEstimates.Every)) return;

		_askedAt = now;
		_ = AskAsync(view.Widened(1.25), [.. stops]);
	}

	private async Task AskAsync(MapViewport view, Location[] stops)
	{
		using var asking = new CancellationTokenSource();

		_asking = asking;

		try
		{
			await area.UpdateAsync(view, stops, asking.Token);

			if (!asking.IsCancellationRequested) _asked = view;
		}
		catch (Exception ex) when (!asking.IsCancellationRequested) { DiagnosticLog.Write($"[Estimate] the view failed: {ex.Message}"); }
		catch (OperationCanceledException) { }
		finally
		{
			_asking = null;
		}
	}

	/// <summary>
	/// The page's tick: the layer payload for the viewport, or null when there is nothing to send (nothing new,
	/// no viewport, below the publishing zoom). The caller sends it to the map as the "vehicles" layer.
	/// </summary>
	public MapScene? Publish(MapViewport? viewport, bool dark)
	{
		if (viewport is null || viewport.Zoom < MinZoom) return null;

		DateTimeOffset now = DateTimeOffset.UtcNow;

		// Positions age out even when nothing new arrives (a dead stream): what left is a reason to send.
		foreach (KeyValuePair<string, LiveVehicle> entry in _latest)
		{
			if (now - entry.Value.Time > MaxAge && _latest.TryRemove(entry.Key, out _))
			{
				_dirty = true;
			}
		}

		// Estimates move with the clock, not with what arrives.
		bool silent = _asked is not null && viewport.Zoom >= EstimateZoom && IsSilent(now);

		if (!_dirty && !silent && _estimated.Count == 0) return null;

		_dirty = false;
		_estimated = silent ? area.Runs.Select(run => run.At(now)).OfType<LiveVehicle>().ToDictionary(vehicle => vehicle.Key) : [];

		IReadOnlyList<LiveVehicle> inView = VehicleLayering.Within(viewport, silent ? _estimated.Values : _latest.Values, maxAge: MaxAge, now: now);

		if (inView.Count == 0)
		{
			// Nothing worth showing any more: clear the layer once, then stay quiet.
			if (_lastSent is null) return null;

			_lastSent = null;

			return MapScene.Empty;
		}

		// What the layer would show, as one number (the map writes the JSON once, when the scene is sent - building
		// it here only to compare meant writing it twice per tick).
		var key = new HashCode();

		key.Add(dark);

		foreach (LiveVehicle vehicle in inView)
		{
			// Four decimals are about ten metres: less is no movement anyone sees.
			key.Add(vehicle.Key);
			key.Add(Math.Round(vehicle.Latitude, 4));
			key.Add(Math.Round(vehicle.Longitude, 4));
			key.Add(vehicle.Delay);
		}

		int sent = key.ToHashCode();

		if (sent == _lastSent) return null;

		_lastSent = sent;

		// The page holds the layer back below the publishing zoom: positions that stop being sent never freeze on the map.
		return new() { Markers = MapScenes.FromVehicles(inView, fit: false, idPrefix: IdPrefix).Markers, Fit = false, MinZoom = MinZoom };
	}

	public void Dispose()
	{
		_disposed = true;
		Pause();
	}

	private async Task PumpAsync(VehicleStreamSubscription subscription)
	{
		// Off the UI thread: the city-wide stream only fills a concurrent table here; the page's tick reads it.
		await foreach (LiveVehicle vehicle in subscription.Reader.ReadAllAsync().ConfigureAwait(false))
		{
			if (_disposed) return;

			_latest[vehicle.Key] = vehicle;
			Interlocked.Exchange(ref _heard, DateTimeOffset.UtcNow.UtcTicks);
			_dirty = true;
		}
	}
}
