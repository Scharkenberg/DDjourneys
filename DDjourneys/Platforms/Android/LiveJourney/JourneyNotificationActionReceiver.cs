using DDjourneys.Core.Diagnostics;
using Android.Content;
using DDjourneys.Core.Tracking;
using DDjourneys.Core.Tracking.Live;

namespace DDjourneys.Platforms.Android.LiveJourney;

/// <summary>
/// Handles the buttons and the swipe of the live notification. The broadcast may start a fresh
/// process, so the tracker is created through the application's service provider when needed, and the
/// work runs under <see cref="BroadcastReceiver.GoAsync"/> so the system does not end it early.
/// </summary>
[BroadcastReceiver(Enabled = true, Exported = false)]
internal sealed class JourneyNotificationActionReceiver : BroadcastReceiver
{
	private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(8);

	public override void OnReceive(Context? context, Intent? intent)
	{
		string? action = intent?.Action;
		string? planId = intent?.GetStringExtra(LiveJourneyNotification.ExtraPlanId);

		if (string.IsNullOrEmpty(action) || string.IsNullOrEmpty(planId))
		{
			return;
		}

		PendingResult? pending = GoAsync();

		_ = Task.Run(
			async () =>
			{
				try
				{
					IServiceProvider? services = IPlatformApplication.Current?.Services;

					// A fresh process has no tracker yet: resolving it attaches it to the bridge.
					_ = services?.GetService<IJourneyTracker>();

					if (services?.GetService<TrackingCallbackBridge>() is { } bridge)
					{
						// A broadcast has about ten seconds: the answer to the system is given in time, the work
						// itself (several calls on a slow network) goes on in the app process.
						await bridge.HandleActionAsync(action, planId).WaitAsync(Deadline).ConfigureAwait(false);
					}
				}
				catch (TimeoutException)
				{
					DiagnosticLog.Write($"[SCHUTZENGEL] Notification action '{action}' still running after {Deadline.TotalSeconds:F0} s; the broadcast is finished.");
				}
				catch (Exception ex)
				{
					DiagnosticLog.Write($"[SCHUTZENGEL] Notification action failed: {ex.Message}");
				}
				finally
				{
					pending?.Finish();
				}
			});
	}
}
