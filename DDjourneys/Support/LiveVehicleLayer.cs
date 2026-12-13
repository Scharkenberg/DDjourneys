using System.Collections.Concurrent;
using DDjourneys.Core.Mapping;
using DDjourneys.Core.Models;
using DDjourneys.Core.Services;

namespace DDjourneys.Support;

/// <summary>
/// The vehicles layer of the explore map: it rides the one shared stream (the hub) and publishes, on the
/// page's tick, only the "vehicles" layer - the per-layer bridge leaves every other layer alone, which is
/// the point of it. While the switch is on it stays subscribed even below the publishing zoom; the last
/// positions age out quietly when the stream dies (the Vehicles page stays the place for connection detail).
/// </summary>
public sealed partial class LiveVehicleLayer : IDisposable
{
	private const string IdPrefix = "v:";

	/// <summary>A position older than this is no longer where the vehicle is.</summary>
	private static readonly TimeSpan MaxAge = TimeSpan.FromSeconds(90);

	/// <summary>Below this zoom a full-vehicle map is noise; the subscription stays, the publish waits.</summary>
	public const double MinZoom = 13;

	private readonly VehicleStreamHub _hub;
	private readonly ConcurrentDictionary<string, LiveVehicle> _latest = new(StringComparer.Ordinal);
	private VehicleStreamSubscription? _subscription;
	private int? _lastSent;
	private volatile bool _dirty;
	private bool _disposed;

	public LiveVehicleLayer(VehicleStreamHub hub)
	{
		ArgumentNullException.ThrowIfNull(hub);

		_hub = hub;
	}

	/// <summary>Whether the layer is receiving positions right now.</summary>
	public bool IsRunning => _subscription is not null;

	/// <summary>Attach to the stream (again); nothing is cleared - the last positions may still be worth showing.</summary>
	public void Start()
	{
		if (_disposed
				|| _subscription is not null)
		{
			return;
		}

		_subscription = _hub.Subscribe();
		_ = PumpAsync(_subscription);
	}

	/// <summary>Detach from the stream; the positions that arrived stay until they age out.</summary>
	public void Pause()
	{
		_subscription?.Dispose();
		_subscription = null;
	}

	/// <summary>The switch was turned off: forget everything, including what was sent.</summary>
	public void Reset()
	{
		_latest.Clear();
		_lastSent = null;
		_dirty = false;
	}

	/// <summary>The theme changed: the next tick sends the same positions in the new colours.</summary>
	public void MarkDirty() => _dirty = true;

	/// <summary>The vehicle behind a marker id ("v:&lt;Key&gt;"), when it is still around.</summary>
	public bool TryGet(string markerId, out LiveVehicle vehicle)
	{
		if (markerId.StartsWith(IdPrefix, StringComparison.Ordinal)
				&& _latest.TryGetValue(markerId[IdPrefix.Length..], out LiveVehicle? found))
		{
			vehicle = found;

			return true;
		}

		vehicle = null!;

		return false;
	}

	/// <summary>
	/// The page's tick: the layer payload for the viewport, or null when there is nothing to send (nothing new,
	/// no viewport, below the publishing zoom). The caller sends it to the map as the "vehicles" layer.
	/// </summary>
	public MapScene? Publish(MapViewport? viewport, bool dark)
	{
		if (viewport is null
			|| viewport.Zoom < MinZoom)
		{
			return null;
		}

		DateTimeOffset now = DateTimeOffset.UtcNow;

		// Positions age out even when nothing new arrives (a dead stream): what left is a reason to send.
		foreach (KeyValuePair<string, LiveVehicle> entry in _latest)
		{
			if (now - entry.Value.Time > MaxAge
				&& _latest.TryRemove(entry.Key, out _))
			{
				_dirty = true;
			}
		}

		if (!_dirty)
		{
			return null;
		}

		_dirty = false;

		IReadOnlyList<LiveVehicle> inView = VehicleLayering.Within(viewport, _latest.Values, maxAge: MaxAge, now: now);

		if (inView.Count == 0)
		{
			// Nothing worth showing any more: clear the layer once, then stay quiet.
			if (_lastSent is null)
			{
				return null;
			}

			_lastSent = null;

			return MapScene.Empty;
		}

		// What the layer would show, as one number (the map writes the JSON once, when the scene is sent - building
		// it here only to compare meant writing it twice per tick).
		var key = new HashCode();

		key.Add(dark);

		foreach (LiveVehicle vehicle in inView)
		{
			key.Add(vehicle.Region);
			key.Add(vehicle.Line);
			key.Add(vehicle.Run);
			key.Add(vehicle.Latitude);
			key.Add(vehicle.Longitude);
			key.Add(vehicle.Delay);
		}

		int sent = key.ToHashCode();

		if (sent == _lastSent)
		{
			return null;
		}

		_lastSent = sent;

		// The page holds the layer back below the publishing zoom: positions that stop being sent never freeze on the map.
		return new() { Markers = MapScenes.FromVehicles(inView, fit: false, idPrefix: IdPrefix).Markers, Fit = false, MinZoom = MinZoom };
	}

	public void Dispose()
	{
		_disposed = true;
		_subscription?.Dispose();
		_subscription = null;
	}

	private async Task PumpAsync(VehicleStreamSubscription subscription)
	{
		// Off the UI thread: the city-wide stream only fills a concurrent table here; the page's tick reads it.
		await foreach (LiveVehicle vehicle in subscription.Reader.ReadAllAsync().ConfigureAwait(false))
		{
			if (_disposed)
			{
				return;
			}

			_latest[vehicle.Key] = vehicle;
			_dirty = true;
		}
	}
}
