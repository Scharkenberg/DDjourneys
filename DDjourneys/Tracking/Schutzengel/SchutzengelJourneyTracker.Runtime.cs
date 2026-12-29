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
		DateTimeOffset synced = DateTimeOffset.MinValue;
		DateTimeOffset last = DateTimeOffset.UtcNow;

		try
		{
			while (!cancellationToken.IsCancellationRequested)
			{
				PendingEffects? effects = null;

				await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);

				try
				{
					DateTimeOffset local = DateTimeOffset.UtcNow;

					// A look comes every few seconds: a long gap means that the system had suspended the app.
					if (local - last > TimeSpan.FromSeconds(90))
					{
						DiagnosticLog.Write($"[Tracking] stood still for {(local - last).TotalSeconds:F0} s");

						// Before the start the planned alert comes all the same: only a journey under way is worth more power.
						if (_underWay) Guarded(_runtime.StoodStill);
					}

					last = local;

					if (local - synced >= SyncEvery())
					{
						synced = local;

						using var sync = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

						_periodicSync = sync;

						try
						{
							effects = await SyncAsync(force: false, sync.Token).ConfigureAwait(false);
						}
						catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
						{
							// Offline, service trouble or a request that ran into its time limit (a cancellation
							// that is not the loop's own): keep counting on the local clock.
							DiagnosticLog.Write($"[SCHUTZENGEL] Sync failed: {ex.Message}");

							effects = Recompute();
						}
						finally { _periodicSync = null; }
					}
					else if (AppVisibility.IsShown || Now > _nextMoment)
					{
						effects = Recompute();
					}
				}
				finally
				{
					_gate.Release();
				}

				if (effects is not null) Dispatch(effects);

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

				if (!await Quietly.DelayAsync(LookAgainIn(), cancellationToken).ConfigureAwait(false)) return;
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

	private volatile CancellationTokenSource? _periodicSync;

	/// <summary>A person's tap does not wait behind the requests of a periodic pass, which hold the gate.</summary>
	private void CancelPeriodicSync()
	{
		try { _periodicSync?.Cancel(); }
		catch (ObjectDisposedException) { }
	}

	/// <summary>
	/// How often the service is asked now: every minute around the moments of a journey, while a change is at risk and
	/// while the app is in sight; seldom mid-ride with the app out of sight, and while journeys only wait.
	/// </summary>
	private TimeSpan SyncEvery()
	{
		DateTimeOffset now = Now;

		if (_calmUntil > now) return CalmSyncInterval;

		TimeSpan seldom = _runtime.SavesPower ? SavingSyncInterval : HiddenSyncInterval;

		bool quiet =
			!AppVisibility.IsShown && !_atRisk
			&& _nextMoment - now > seldom
			&& now - _lastMoment > TimeSpan.FromMinutes(1);

		return quiet ? seldom : SyncInterval;
	}

	private TimeSpan LookAgainIn() =>
		_surface.PlansAlerts && !AppVisibility.IsShown && _nextMoment - Now > HiddenLookInterval ? HiddenLookInterval : RenderInterval;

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
