using DDjourneys.Core.Diagnostics;
using Android.App;
using Android.Content;
using DDjourneys.Core.Tracking.Live;

namespace DDjourneys.Platforms.Android.LiveJourney;

/// <summary>The Android live notification (Android 16 live update, progress notification before).</summary>
internal sealed class AndroidLiveJourneySurface : ILiveJourneySurface
{
	public bool IsSupported => true;

	public bool PlansAlerts => true;

	public void Plan(IReadOnlyList<PlannedAlert> alerts) => JourneyAlarms.Plan(alerts);

	public void Show(LiveJourneyContent content) => LiveJourneyNotification.Show(content);

	public void Dismiss() => LiveJourneyNotification.Dismiss();

	public void ShowAlert(JourneyAlert alert)
	{
		LiveJourneyNotification.ShowAlert(alert.PlanId, alert.Kind, alert.Title, alert.Text, alert.Gentle);
	}

	public void ClearAlert(string planId, JourneyAlertKind kind) => LiveJourneyNotification.ClearAlerts(planId, kind);

	public void ClearAlerts(string planId) => LiveJourneyNotification.ClearAlerts(planId);
}

/// <summary>
/// A data-sync foreground service keeps polling alive with the screen off, from shortly before a journey on. Until then
/// nothing runs: an alarm wakes the app (Android 15 allows such a service six hours a day).
/// </summary>
internal sealed class AndroidTrackingRuntime : ITrackingRuntime
{
	private static volatile bool _isWanted;

	/// <summary>The tracker follows a journey right now.</summary>
	public static bool IsWanted => _isWanted;

	public bool TryKeepAlive()
	{
		_isWanted = true;

		return JourneyTrackingForegroundService.TryStart();
	}

	public void Release()
	{
		_isWanted = false;
		JourneyTrackingForegroundService.Stop();
	}

	public bool CanWake => true;

	public void WakeAt(DateTimeOffset? at) => JourneyAlarms.WakeAt(at);

	public bool SavesPower =>
		(global::Android.App.Application.Context.GetSystemService(Context.PowerService) as global::Android.OS.PowerManager)?.IsPowerSaveMode == true;
}

/// <summary>POST_NOTIFICATIONS (Android 13+) and the user's per-app notification switch.</summary>
internal sealed class AndroidNotificationAccess : INotificationAccess
{
	public Task<bool> CanNotifyAsync(CancellationToken cancellationToken = default)
	{
		try
		{
			var manager =
				global::Android.App.Application.Context.GetSystemService(Context.NotificationService)
					as NotificationManager;

			return Task.FromResult(manager?.AreNotificationsEnabled() ?? false);
		}
		catch (Exception ex)
		{
			DiagnosticLog.Write($"[TRACKING] Notification state unreadable: {ex.Message}");

			return Task.FromResult(false);
		}
	}

	public async Task RequestAsync()
	{
		if (!OperatingSystem.IsAndroidVersionAtLeast(33)) return;

		try
		{
			await MainThread.InvokeOnMainThreadAsync(
				async () =>
				{
					if (await Permissions.CheckStatusAsync<Permissions.PostNotifications>()
						!= PermissionStatus.Granted)
					{
						await Permissions.RequestAsync<Permissions.PostNotifications>();
					}
				}).ConfigureAwait(false);
		}
		catch (Exception ex)
		{
			DiagnosticLog.Write($"[TRACKING] Notification permission request failed: {ex.Message}");
		}
	}
}
