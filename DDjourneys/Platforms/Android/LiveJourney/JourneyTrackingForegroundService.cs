using DDjourneys.Core.Diagnostics;
using Android.App;
using Android.Content;
using Android.OS;

using DDjourneys.Core.Tracking.Live;

namespace DDjourneys.Platforms.Android.LiveJourney;

/// <summary>
/// Keeps the process alive while a journey is active or about to start, so the polling loop of the
/// tracker keeps running with the screen off. The notification it shows is the live notification.
/// </summary>
[Service(
	Enabled = true,
	Exported = false,
	ForegroundServiceType = global::Android.Content.PM.ForegroundService.TypeDataSync)]
public sealed class JourneyTrackingForegroundService : Service
{
	private static readonly Lock Gate = new();

	// Android ends the whole app when a service is stopped between its start and its first notification.
	private static bool _starting;
	private static bool _stopOnceStarted;

	/// <summary>False if the system refuses (for example a start from the background).</summary>
	public static bool TryStart()
	{
		lock (Gate)
		{
			_starting = true;
			_stopOnceStarted = false;
		}

		try
		{
			Context context = global::Android.App.Application.Context;
			var intent = new Intent(context, typeof(JourneyTrackingForegroundService));

			if (OperatingSystem.IsAndroidVersionAtLeast(26))
			{
				context.StartForegroundService(intent);
			}
			else
			{
				context.StartService(intent);
			}

			return true;
		}
		catch (Exception ex)
		{
			DiagnosticLog.Write($"[SCHUTZENGEL] Foreground service not started: {ex.Message}");

			lock (Gate)
			{
				_starting = false;
			}

			return false;
		}
	}

	public static void Stop()
	{
		lock (Gate)
		{
			if (_starting)
			{
				_stopOnceStarted = true;

				return;
			}
		}

		try
		{
			Context context = global::Android.App.Application.Context;

			context.StopService(new Intent(context, typeof(JourneyTrackingForegroundService)));
		}
		catch (Exception ex)
		{
			DiagnosticLog.Write($"[SCHUTZENGEL] Foreground service not stopped: {ex.Message}");
		}
	}

	public override IBinder? OnBind(Intent? intent) => null;

	public override StartCommandResult OnStartCommand(Intent? intent, StartCommandFlags flags, int startId)
	{
		try
		{
			Notification notification =
				LiveJourneyNotification.Last ?? LiveJourneyNotification.BuildFallback();

			if (OperatingSystem.IsAndroidVersionAtLeast(29))
			{
				StartForeground(LiveJourneyNotification.LiveNotificationId, notification,
					global::Android.Content.PM.ForegroundService.TypeDataSync);
			}
			else
			{
				StartForeground(LiveJourneyNotification.LiveNotificationId, notification);
			}
		}
		catch (Exception ex)
		{
			// The system may refuse (Android 12+: not allowed from the background; Android 15: the day's
			// data-sync time is used up). An exception here would end the whole app: the service steps back
			// instead and the tracker is told, exactly as when the system ends the service itself.
			DiagnosticLog.Write($"[SCHUTZENGEL] Foreground service not started: {ex.GetType().Name}: {ex.Message}");

			Bridge()?.ServiceStopped();
			StopSelf();
		}

		bool stop;

		lock (Gate)
		{
			_starting = false;
			stop = _stopOnceStarted;
		}

		if (stop) StopSelf(startId);

		// The tracker restarts the service when the app is opened again.
		return StartCommandResult.NotSticky;
	}

	/// <summary>
	/// Android 15 ends data-sync services after six hours a day; stopping in time avoids a crash. What was shown last stays,
	/// quietly and with its time: the planned alerts and the wakes at the journey's moments go on without the service.
	/// </summary>
	[System.Runtime.Versioning.SupportedOSPlatform("android35.0")]
	public override void OnTimeout(int startId, global::Android.Content.PM.ForegroundService fgsType)
	{
		DiagnosticLog.Write("[SCHUTZENGEL] The system ended the foreground service");

		Bridge()?.ServiceStopped();
		LiveJourneyNotification.Leave();
		StopSelf();
	}

	/// <summary>
	/// Says nothing to the tracker: this comes late, when the next journey may already have started the service again. The
	/// notification belongs to the live presentation, which removes it itself.
	/// </summary>
	public override void OnDestroy()
	{
		StopForeground(LiveJourneyNotification.Last is null ? StopForegroundFlags.Remove : StopForegroundFlags.Detach);

		base.OnDestroy();
	}

	/// <summary>The injected bridge; this component is created by the system, so DI is reached by lookup.</summary>
	private static TrackingCallbackBridge? Bridge() =>
		IPlatformApplication.Current?.Services.GetService<TrackingCallbackBridge>();
}
