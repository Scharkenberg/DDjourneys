using CoreLocation;
using DDjourneys.Core.Diagnostics;
using DDjourneys.Core.Tracking;
using DDjourneys.Core.Tracking.Live;
using UserNotifications;

namespace DDjourneys.Platforms.iOS.LiveJourney;

/// <summary>
/// The followed journey as one quiet local notification that is replaced whenever there is something new to do, and
/// alerts beside it. (A Live Activity needs a Swift extension of its own.)
/// </summary>
internal sealed class IosLiveJourneySurface : ILiveJourneySurface
{
	private readonly Lock _gate = new();
	private string _shown = string.Empty;

	public bool IsSupported => true;

	public bool ShowsPaused => true;

	public void Show(LiveJourneyContent content)
	{
		try
		{
			string key = LivePresentationRules.LayoutKey(content);

			lock (_gate)
			{
				// What moves with the clock alone is not worth a new notification.
				if (_shown == key) return;

				_shown = key;
			}

			string body = string.IsNullOrEmpty(content.SubText) ? content.Text : $"{content.Text}\n{content.SubText}";
			string? category =
				content.PlanId.Length == 0 ? null
					: content.Phase == TrackingPhase.Paused ? NotificationHost.Paused
					: content.Ongoing ? NotificationHost.Running : null;

			NotificationHost.Post(NotificationHost.Live, content.Title, body, category, content.PlanId, quiet: true);
		}
		catch (Exception ex) { DiagnosticLog.Write($"[NOTIFY] live notification failed: {ex.Message}"); }
	}

	public void Dismiss()
	{
		lock (_gate)
		{
			_shown = string.Empty;
		}

		try { NotificationHost.Remove(NotificationHost.Live); }
		catch (Exception ex) { DiagnosticLog.Write($"[NOTIFY] removal failed: {ex.Message}"); }
	}

	public void ShowAlert(JourneyAlert alert)
	{
		try
		{
			NotificationHost.Post(IdOf(alert.PlanId, alert.Kind), alert.Title, alert.Text,
				alert.Kind == JourneyAlertKind.Problem ? NotificationHost.Problem : null, alert.PlanId,
				quiet: alert.Gentle || alert.Kind == JourneyAlertKind.Arrived);
		}
		catch (Exception ex) { DiagnosticLog.Write($"[NOTIFY] alert failed: {ex.Message}"); }
	}

	public void ClearAlerts(string planId)
	{
		try { NotificationHost.Remove([.. Enum.GetValues<JourneyAlertKind>().Select(kind => IdOf(planId, kind))]); }
		catch (Exception ex) { DiagnosticLog.Write($"[NOTIFY] removal failed: {ex.Message}"); }
	}

	private static string IdOf(string planId, JourneyAlertKind kind) => $"alert.{kind}.{planId}";
}

/// <summary>
/// iOS suspends an app a few seconds after it leaves the screen; one that receives its location goes on. While a journey
/// is followed the app therefore asks for the coarsest position there is (cell towers, no GPS) and ignores it: what
/// counts is that the journey keeps updating. Without the permission it updates while the app is open.
/// </summary>
internal sealed class IosTrackingRuntime : CLLocationManagerDelegate, ITrackingRuntime
{
	private CLLocationManager? _manager;
	private bool _wanted;

	public bool TryKeepAlive()
	{
		MainThread.BeginInvokeOnMainThread(() =>
		{
			_wanted = true;

			// Setting the delegate reports the present permission at once (DidChangeAuthorization), and every change later.
			if (_manager is null)
			{
				_manager = new CLLocationManager { DesiredAccuracy = CLLocation.AccuracyThreeKilometers, PausesLocationUpdatesAutomatically = false };
				_manager.Delegate = this;
			}
			else
			{
				DidChangeAuthorization(_manager);
			}
		});

		return true;
	}

	public void Release() =>
		MainThread.BeginInvokeOnMainThread(() =>
		{
			_wanted = false;
			_manager?.StopUpdatingLocation();
		});

	public override void DidChangeAuthorization(CLLocationManager manager)
	{
		if (!_wanted) return;

		switch (manager.AuthorizationStatus)
		{
			case CLAuthorizationStatus.NotDetermined:
				manager.RequestWhenInUseAuthorization();
				break;

			case CLAuthorizationStatus.AuthorizedWhenInUse or CLAuthorizationStatus.AuthorizedAlways:
				manager.AllowsBackgroundLocationUpdates = true;
				manager.StartUpdatingLocation();
				break;
		}
	}

	public override void LocationsUpdated(CLLocationManager manager, CLLocation[] locations) { }

	public override void Failed(CLLocationManager manager, Foundation.NSError error) =>
		DiagnosticLog.Write($"[Tracking] keep-alive position: {error.LocalizedDescription}");
}

internal sealed class IosNotificationAccess : INotificationAccess
{
	public async Task<bool> CanNotifyAsync(CancellationToken cancellationToken = default)
	{
		try
		{
			UNNotificationSettings settings = await UNUserNotificationCenter.Current.GetNotificationSettingsAsync().ConfigureAwait(false);

			return settings.AuthorizationStatus != UNAuthorizationStatus.Denied;
		}
		catch (Exception ex)
		{
			DiagnosticLog.Write($"[NOTIFY] settings unavailable: {ex.Message}");

			return true;
		}
	}

	public async Task RequestAsync()
	{
		try
		{
			await UNUserNotificationCenter.Current
				.RequestAuthorizationAsync(UNAuthorizationOptions.Alert | UNAuthorizationOptions.Sound).ConfigureAwait(false);
		}
		catch (Exception ex) { DiagnosticLog.Write($"[NOTIFY] permission not asked: {ex.Message}"); }
	}
}
