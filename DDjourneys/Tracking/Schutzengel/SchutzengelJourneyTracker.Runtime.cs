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
using DDjourneys.Core.Tracking.Live;
using DDjourneys.Localization;
using DDjourneys.Support;
using Location = DDjourneys.Core.Models.Location;

namespace DDjourneys.Tracking.Schutzengel;

internal sealed partial class SchutzengelJourneyTracker
{
	// ----- Runtime: polling loop and foreground service -----

	private void UpdateRuntime(bool run)
	{
		lock (_runtimeGate)
		{
			if (_disposed) return;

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
		DateTimeOffset last = DateTimeOffset.UtcNow;

		try
		{
			while (!cancellationToken.IsCancellationRequested)
			{
				PendingEffects effects;

				await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);

				try
				{
					DateTimeOffset local = DateTimeOffset.UtcNow;

					// A pass comes every few seconds: a long gap means that the system had suspended the app.
					if (local - last > TimeSpan.FromMinutes(1)) DiagnosticLog.Write($"[Tracking] stood still for {(local - last).TotalSeconds:F0} s");

					last = local;

					if (local >= nextSync)
					{
						// Calm (journeys only waiting): seldom, but back at the normal rate the moment calm ends.
						DateTimeOffset normal = local + SyncInterval;
						DateTimeOffset calm = local + CalmSyncInterval;
						nextSync = _calmUntil <= normal ? normal : _calmUntil < calm ? _calmUntil : calm;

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

				if (!await Quietly.DelayAsync(RenderInterval, cancellationToken).ConfigureAwait(false))
				{
					return;
				}
			}
		}
		catch (OperationCanceledException) { }
		catch (Exception ex) { DiagnosticLog.Write($"[SCHUTZENGEL] Polling loop ended: {ex}"); }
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
			if (_disposed) return;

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
		catch (ObjectDisposedException) { }

		if (stopService)
		{
			Guarded(_runtime.Release);
		}

		_events.Dispose();
		_ownedHttp?.Dispose();
	}
}
