using Android.Content;
using DDjourneys.Core.Diagnostics;
using DDjourneys.Core.Tracking.Live;
using DDjourneys.Tracking;

namespace DDjourneys.Platforms.Android.LiveJourney;

/// <summary>
/// The buttons and the swipe of the live notification. The broadcast may start a fresh process;
/// <see cref="BroadcastReceiver.GoAsync"/> keeps the system from ending it early.
/// </summary>
[BroadcastReceiver(Enabled = true, Exported = false)]
internal sealed class JourneyNotificationActionReceiver : BroadcastReceiver
{
	private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(8);

	public override void OnReceive(Context? context, Intent? intent)
	{
		string? action = intent?.Action;
		string? planId = intent?.GetStringExtra(TrackingActions.PlanIdKey);

		if (string.IsNullOrEmpty(action) || string.IsNullOrEmpty(planId)) return;

		PendingResult? pending = GoAsync();

		_ = Task.Run(
			async () =>
			{
				try
				{
					// A broadcast has about ten seconds: the answer to the system is given in time, the work
					// itself (several calls on a slow network) goes on in the app process.
					await TrackingEntry.Bridge().HandleActionAsync(action, planId).WaitAsync(Deadline).ConfigureAwait(false);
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
