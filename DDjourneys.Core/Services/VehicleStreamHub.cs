using System.Threading.Channels;
using DDjourneys.Core.Diagnostics;
using DDjourneys.Core.Models;
using DDjourneys.Core.Providers.Abstractions;

namespace DDjourneys.Core.Services;

/// <summary>Where the one shared stream stands.</summary>
public enum VehicleStreamState
{
	/// <summary>Nobody is listening; the socket is closed.</summary>
	Idle,

	/// <summary>A session is opening or re-opening.</summary>
	Connecting,

	/// <summary>Positions are arriving.</summary>
	Live,

	/// <summary>The stream ended or failed; the hub reconnects.</summary>
	Degraded
}

/// <summary>
/// The handle a consumer holds: what arrives from the stream, until it is disposed. Disposing detaches the
/// consumer; when the last one leaves, the socket lingers a moment before it is closed.
/// </summary>
public sealed class VehicleStreamSubscription(ChannelReader<LiveVehicle> reader, Action disposed) : IDisposable
{
	public ChannelReader<LiveVehicle> Reader { get; } = reader;

	public void Dispose() => disposed();
}

/// <summary>
/// One unfiltered TLMS stream for every consumer (the Vehicles page, the map's vehicle layer). Each subscriber has a
/// bounded channel: a slow one drops the oldest positions instead of holding the loop back. The socket opens with the
/// first subscriber and closes, after a short linger (pane switches do not churn it), when the last one leaves.
/// </summary>
public sealed class VehicleStreamHub(IEnumerable<ILiveVehicleProvider> providers, TimeSpan? linger = null) : IDisposable
{
	private const int ChannelCapacity = 512;

	/// <summary>How long the socket stays up after the last consumer left, so pane switches do not churn it.</summary>
	public static readonly TimeSpan DefaultLinger = TimeSpan.FromSeconds(10);

	/// <summary>The pauses between the reconnects of a broken stream; the last one repeats.</summary>
	private static readonly TimeSpan[] ReconnectPauses =
		[TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(20)];

	private readonly ILiveVehicleProvider? _provider = providers.FirstOrDefault();
	private readonly TimeSpan _linger = linger ?? DefaultLinger;
	private readonly Lock _gate = new();
	private readonly List<Channel<LiveVehicle>> _channels = [];
	private CancellationTokenSource? _session;
	private Timer? _lingerTimer;
	private VehicleStreamState _state = VehicleStreamState.Idle;
	private bool _running;

	/// <summary>Where the stream stands; fired on a background thread - consumers marshal before touching views.</summary>
	public event Action<VehicleStreamState>? StateChanged;

	public VehicleStreamState State
	{
		get
		{
			lock (_gate)
			{
				return _state;
			}
		}
	}

	public VehicleStreamSubscription Subscribe()
	{
		Channel<LiveVehicle> channel =
			Channel.CreateBounded<LiveVehicle>(
				new BoundedChannelOptions(ChannelCapacity) { FullMode = BoundedChannelFullMode.DropOldest });

		CancellationTokenSource? start = null;

		lock (_gate)
		{
			_channels.Add(channel);

			_lingerTimer?.Dispose();
			_lingerTimer = null;

			// A session that was asked to end (the linger ran out) is as good as gone: a consumer arriving in
			// the moment before it winds down starts a fresh one instead of being completed with it.
			if ((!_running || _session is { IsCancellationRequested: true }) && _provider is not null)
			{
				_running = true;
				start = new CancellationTokenSource();
				_session = start;
			}
		}

		if (start is not null)
		{
			_ = RunAsync(start);
		}

		return new VehicleStreamSubscription(channel.Reader, () => Unsubscribe(channel));
	}

	private void Unsubscribe(Channel<LiveVehicle> channel)
	{
		// A detached reader must end: a consumer that pumps the channel would wait on it for ever.
		channel.Writer.TryComplete();

		lock (_gate)
		{
			_channels.Remove(channel);

			if (_channels.Count == 0 && _running && _lingerTimer is null)
			{
				_lingerTimer = new Timer(_ => CloseAfterLinger(), null, _linger, Timeout.InfiniteTimeSpan);
			}
		}
	}

	private void CloseAfterLinger()
	{
		lock (_gate)
		{
			_lingerTimer?.Dispose();
			_lingerTimer = null;

			if (_channels.Count > 0) return;

			_session?.Cancel();
		}
	}

	private async Task RunAsync(CancellationTokenSource session)
	{
		int failures = 0;
		CancellationToken token = session.Token;

		while (!token.IsCancellationRequested)
		{
			SetState(VehicleStreamState.Connecting);

			bool delivered = false;

			try
			{
				await foreach (LiveVehicle vehicle in
					_provider!.StreamAsync(new VehicleFilter(), token))
				{
					if (token.IsCancellationRequested) break;

					if (!delivered) SetState(VehicleStreamState.Live);

					delivered = true;
					FanOut(vehicle);
				}
			}
			catch (OperationCanceledException)
				when (token.IsCancellationRequested)
			{
				break;
			}
			catch (Exception ex)
			{
				// Any other cancellation (a timeout inside the session) is a failed session: reconnect.
				DiagnosticLog.Write($"Live vehicles failed: {ex}");
			}

			if (token.IsCancellationRequested) break;

			// The stream ended without anybody asking: reconnect, after a longer pause each time it carried nothing.
			SetState(VehicleStreamState.Degraded);

			failures = delivered ? 0 : failures + 1;

			if (!await Quietly.DelayAsync(ReconnectPauses[Math.Min(failures, ReconnectPauses.Length - 1)], token))
			{
				break;
			}
		}

		// Only the session that is still the current one winds the hub down; an older one that a newer
		// has replaced leaves the channels (and the state) to its successor.
		if (CompleteAll(session))
		{
			SetState(VehicleStreamState.Idle);
		}
	}

	private void FanOut(LiveVehicle vehicle)
	{
		lock (_gate)
		{
			foreach (Channel<LiveVehicle> channel in _channels)
			{
				channel.Writer.TryWrite(vehicle);
			}
		}
	}

	private bool CompleteAll(CancellationTokenSource session)
	{
		lock (_gate)
		{
			if (!ReferenceEquals(_session, session)) return false;

			foreach (Channel<LiveVehicle> channel in _channels) channel.Writer.TryComplete();

			_channels.Clear();
			_running = false;
			_session = null;
		}

		return true;
	}

	private void SetState(VehicleStreamState next)
	{
		Action<VehicleStreamState>? fire;

		lock (_gate)
		{
			if (_state == next) return;

			_state = next;
			fire = StateChanged;
		}

		try
		{
			fire?.Invoke(next);
		}
		catch (Exception ex)
		{
			// A subscriber's trouble (a handler of a page that is gone) must not end the session loop this
			// runs in: the hub would stay marked as running with nothing behind it.
			DiagnosticLog.Write($"Live vehicles: a state subscriber failed: {ex.Message}");
		}
	}

	public void Dispose()
	{
		lock (_gate)
		{
			_lingerTimer?.Dispose();
			_lingerTimer = null;
			_session?.Cancel();
		}
	}
}
