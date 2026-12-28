using CoreLocation;
using DDjourneys.Core.Diagnostics;
using DDjourneys.Core.Tracking;
using DDjourneys.Core.Tracking.Live;
using UserNotifications;

namespace DDjourneys.Platforms.iOS.LiveJourney;

/// <summary>
/// The followed journey as a Live Activity (<see cref="LiveActivityBridge"/>); where none can be shown, as one quiet local
/// notification that is replaced whenever there is something new to do. Alerts come beside it, the ones whose moment is
/// known (start, get off) through the system's own clock, so they come while the app is suspended, too.
/// </summary>
internal sealed class IosLiveJourneySurface : ILiveJourneySurface
{
	private const string PlannedPrefix = "planned.";

	/// <summary>iOS keeps the 64 soonest requests of an app; the rest is planned as those pass.</summary>
	private const int MostPlanned = 40;

	private readonly Lock _gate = new();
	private readonly Dictionary<string, PlannedAlert> _planned = new(StringComparer.Ordinal);

	/// <summary>Per plan and kind: when the system last raised a planned alert.</summary>
	private readonly Dictionary<(string PlanId, JourneyAlertKind Kind), DateTimeOffset> _raised = new();

	private string _shown = string.Empty;
	private LiveJourneyContent? _content;
	private bool _isActivity;
	private bool _plannedBefore;

	public bool IsSupported => true;

	public bool ShowsPaused => true;

	public bool PlansAlerts => true;

	public void Show(LiveJourneyContent content)
	{
		try
		{
			lock (_gate)
			{
				_content = content;
				Present(content);
			}
		}
		catch (Exception ex) { DiagnosticLog.Write($"[NOTIFY] live presentation failed: {ex.Message}"); }
	}

	/// <summary>The app is in front, where alone a Live Activity can be started: one that could not start before does now.</summary>
	public void OnForeground()
	{
		try
		{
			lock (_gate)
			{
				if (_content is null) LiveActivityBridge.Sweep();
				else if (!_isActivity) Present(_content);
			}
		}
		catch (Exception ex) { DiagnosticLog.Write($"[NOTIFY] live presentation failed: {ex.Message}"); }
	}

	private void Present(LiveJourneyContent content)
	{
		// Nothing moves in a paused journey: a notification with its button to resume is enough.
		if (content.PlanId.Length > 0 && content.Phase != TrackingPhase.Paused)
		{
			if (LiveActivityBridge.Show(content) != LiveActivityState.Unavailable)
			{
				_isActivity = true;

				if (_shown.Length > 0) NotificationHost.Remove(NotificationHost.Live);

				_shown = string.Empty;

				return;
			}
		}
		else if (_isActivity)
		{
			LiveActivityBridge.End();
		}

		_isActivity = false;

		// What moves with the clock alone is not worth a new notification.
		string key = LivePresentationRules.LayoutKey(content);

		if (_shown == key) return;

		_shown = key;

		string body = string.IsNullOrEmpty(content.SubText) ? content.Text : $"{content.Text}\n{content.SubText}";
		string? category =
			content.PlanId.Length == 0 ? null
				: content.Phase == TrackingPhase.Paused ? NotificationHost.Paused
				: content.Ongoing ? NotificationHost.Running : null;

		NotificationHost.Post(NotificationHost.Live, content.Title, body, category, content.PlanId, quiet: true);
	}

	public void Dismiss()
	{
		try
		{
			lock (_gate)
			{
				_shown = string.Empty;
				_content = null;
				_isActivity = false;
				LiveActivityBridge.End();
				NotificationHost.Remove(NotificationHost.Live);
			}
		}
		catch (Exception ex) { DiagnosticLog.Write($"[NOTIFY] removal failed: {ex.Message}"); }
	}

	public void Plan(IReadOnlyList<PlannedAlert> alerts)
	{
		try
		{
			lock (_gate)
			{
				DateTimeOffset now = DateTimeOffset.UtcNow;
				Dictionary<string, PlannedAlert> next =
					alerts.OrderBy(item => item.At).Take(MostPlanned)
						.ToDictionary(item => $"{PlannedPrefix}{IdOf(item.Alert.PlanId, item.Alert.Kind)}.{item.Part}", StringComparer.Ordinal);

				foreach ((string id, PlannedAlert old) in _planned)
				{
					if (next.ContainsKey(id)) continue;

					if (old.At <= now) _raised[(old.Alert.PlanId, old.Alert.Kind)] = old.At;
					else
					{
						_raised.Remove((old.Alert.PlanId, old.Alert.Kind));
						NotificationHost.CallOff(id);
					}
				}

				foreach ((string id, PlannedAlert item) in next)
				{
					if (_planned.TryGetValue(id, out PlannedAlert? same) && same == item) continue;

					NotificationHost.Post(id, item.Alert.Title, item.Alert.Text, null, item.Alert.PlanId, silent: item.Alert.Gentle, at: item.At);
				}

				// What an earlier run of the app planned for journeys that are no longer followed.
				if (!_plannedBefore) NotificationHost.CallOffOthers(PlannedPrefix, next.Keys.ToHashSet(StringComparer.Ordinal));

				_plannedBefore = true;
				_planned.Clear();

				foreach ((string id, PlannedAlert item) in next) _planned[id] = item;
			}

			DiagnosticLog.Write($"[NOTIFY] {alerts.Count} alert(s) planned");
		}
		catch (Exception ex) { DiagnosticLog.Write($"[NOTIFY] planning failed: {ex.Message}"); }
	}

	public void ShowAlert(JourneyAlert alert)
	{
		try
		{
			lock (_gate)
			{
				// The system's clock has raised it, maybe minutes ago while the app was suspended.
				if (_raised.Remove((alert.PlanId, alert.Kind), out DateTimeOffset at)
					&& DateTimeOffset.UtcNow - at < TimeSpan.FromMinutes(10))
				{
					return;
				}
			}

			// Gentle is a banner without a sound: a quiet notification is not seen at all on the iPhone.
			NotificationHost.Post(IdOf(alert.PlanId, alert.Kind), alert.Title, alert.Text,
				alert.Kind == JourneyAlertKind.Problem ? NotificationHost.Problem : null, alert.PlanId,
				silent: alert.Gentle || alert.Kind == JourneyAlertKind.Arrived);
		}
		catch (Exception ex) { DiagnosticLog.Write($"[NOTIFY] alert failed: {ex.Message}"); }
	}

	public void ClearAlert(string planId, JourneyAlertKind kind)
	{
		try
		{
			string id = IdOf(planId, kind);

			NotificationHost.RemoveDelivered(shown => shown == id || shown.StartsWith($"{PlannedPrefix}{id}.", StringComparison.Ordinal));
		}
		catch (Exception ex) { DiagnosticLog.Write($"[NOTIFY] removal failed: {ex.Message}"); }
	}

	public void ClearAlerts(string planId)
	{
		foreach (JourneyAlertKind kind in Enum.GetValues<JourneyAlertKind>()) ClearAlert(planId, kind);
	}

	private static string IdOf(string planId, JourneyAlertKind kind) => $"alert.{kind}.{planId}";
}

/// <summary>
/// iOS suspends an app a few seconds after it leaves the screen; one that receives its location goes on. While a journey
/// is followed the app therefore asks for its position and ignores it: what counts is that the journey keeps updating.
/// Since iOS 16.4 that takes an accuracy of 100 m or better without a distance filter, or the location indicator (Apple,
/// developer.apple.com/forums/thread/726945). The indicator is on, so the coarsest accuracy is asked for: it needs no
/// satellites and hardly any power. Should the app be suspended all the same during a journey, the rest of this run asks
/// for 100 m, not in Low Power Mode. While the app is in front nothing is asked for: it runs anyway.
/// Location off is an ordinary way to use the iPhone: the journey then updates while the app is open, and the alerts
/// planned with the system come all the same.
/// </summary>
internal sealed class IosTrackingRuntime : CLLocationManagerDelegate, ITrackingRuntime
{
	private CLLocationManager? _manager;
	private CLBackgroundActivitySession? _session;
	private bool _wanted;
	private bool _inFront = true;
	private volatile bool _denied;

	public bool RunsHidden => !_denied;

	public bool SavesPower => Foundation.NSProcessInfo.ProcessInfo.LowPowerModeEnabled;

	public bool TryKeepAlive()
	{
		MainThread.BeginInvokeOnMainThread(() =>
		{
			_wanted = true;

			// Setting the delegate reports the present permission at once (DidChangeAuthorization), and every change later.
			if (_manager is null)
			{
				_inFront = UIKit.UIApplication.SharedApplication.ApplicationState != UIKit.UIApplicationState.Background;
				_manager =
					new CLLocationManager
					{
						DesiredAccuracy = CLLocation.AccuracyThreeKilometers,
						DistanceFilter = CLLocationDistance.FilterNone,
						PausesLocationUpdatesAutomatically = false,
						ShowsBackgroundLocationIndicator = true
					};
				_manager.Delegate = this;
			}
			else
			{
				DidChangeAuthorization(_manager);
			}
		});

		return true;
	}

	/// <summary>
	/// The app is in front, where alone iOS shows its question for the location: one asked for in the background is lost.
	/// </summary>
	public void OnForeground() =>
		MainThread.BeginInvokeOnMainThread(() =>
		{
			_inFront = true;

			if (_manager is { } manager) DidChangeAuthorization(manager);
		});

	/// <summary>The app is about to leave the screen: the last moment at which iOS lets it start.</summary>
	public void OnLeaving()
	{
		_inFront = false;

		if (_session is not null) _manager?.StartUpdatingLocation();
	}

	public void Release() =>
		MainThread.BeginInvokeOnMainThread(() =>
		{
			_wanted = false;
			_manager?.StopUpdatingLocation();
			_manager?.DesiredAccuracy = CLLocation.AccuracyThreeKilometers;
			_session?.Invalidate();
			_session = null;
			DiagnosticLog.Write("[Tracking] keep-alive ended");
		});

	public void StoodStill() =>
		MainThread.BeginInvokeOnMainThread(() =>
		{
			// Without a session the location is not allowed (yet), and the accuracy was not the reason.
			if (SavesPower || _session is null || _manager is not { } manager || manager.DesiredAccuracy <= CLLocation.AccuracyHundredMeters) return;

			manager.DesiredAccuracy = CLLocation.AccuracyHundredMeters;
			DiagnosticLog.Write("[Tracking] keep-alive: suspended with coarse location, 100 m from now on");
		});

	public override void DidChangeAuthorization(CLLocationManager manager)
	{
		_denied = manager.AuthorizationStatus is CLAuthorizationStatus.Denied or CLAuthorizationStatus.Restricted;

		if (!_wanted) return;

		DiagnosticLog.Write($"[Tracking] keep-alive, location permission: {manager.AuthorizationStatus}");

		switch (manager.AuthorizationStatus)
		{
			case CLAuthorizationStatus.NotDetermined:
				manager.RequestWhenInUseAuthorization();
				break;

			case CLAuthorizationStatus.AuthorizedWhenInUse or CLAuthorizationStatus.AuthorizedAlways:
				manager.AllowsBackgroundLocationUpdates = true;
				_session ??= CLBackgroundActivitySession.Create();

				if (_inFront) manager.StopUpdatingLocation();
				else manager.StartUpdatingLocation();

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

			DiagnosticLog.Write($"[NOTIFY] permission {settings.AuthorizationStatus}, banners {settings.AlertSetting}, "
				+ $"centre {settings.NotificationCenterSetting}, lock screen {settings.LockScreenSetting}, sound {settings.SoundSetting}");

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
