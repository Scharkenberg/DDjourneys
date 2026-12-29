using System.Text.Json.Nodes;
using Android.App;
using Android.Content;
using DDjourneys.Core.Diagnostics;
using DDjourneys.Core.Tracking;
using DDjourneys.Core.Tracking.Live;

namespace DDjourneys.Platforms.Android.LiveJourney;

/// <summary>
/// The alerts whose moment is known and the next time the tracker has something to do, handed to Android's alarm clock:
/// they come with the phone asleep and after the app has ended. One alarm stands for the soonest of them; all are kept on
/// the device, because a restart and an update of the app drop every alarm.
/// </summary>
[BroadcastReceiver(Enabled = true, Exported = false)]
[IntentFilter([Intent.ActionBootCompleted, Intent.ActionMyPackageReplaced])]
internal sealed class JourneyAlarms : BroadcastReceiver
{
	private const string StoreKey = "tracking.alarms";
	private const int RequestCode = 7316;

	/// <summary>An alert that comes later than this (the phone was off) has nothing more to say.</summary>
	private static readonly TimeSpan StillUseful = TimeSpan.FromMinutes(10);

	/// <summary>A broadcast has about ten seconds.</summary>
	private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(8);

	/// <summary>Until the tracker names its next time: when to try again if this wake reaches no network.</summary>
	private static readonly TimeSpan TryAgain = TimeSpan.FromMinutes(10);

	private static readonly Lock Gate = new();

	private static List<PlannedAlert>? _alerts;
	private static DateTimeOffset? _wakeAt;

	public static void Plan(IReadOnlyList<PlannedAlert> alerts) =>
		Change(() => _alerts = [.. alerts]);

	public static void WakeAt(DateTimeOffset? at) =>
		Change(() => _wakeAt = at);

	private static void Change(Action change)
	{
		try
		{
			lock (Gate)
			{
				Load();

				// What is due belongs to the user, whoever comes first: the alarm or the tracker with a new plan.
				RaiseDue();
				change();
				Keep();
				Arm();
			}
		}
		catch (Exception ex) { DiagnosticLog.Write($"[NOTIFY] planning failed: {ex.Message}"); }
	}

	public override void OnReceive(Context? context, Intent? intent)
	{
		bool restarted = intent?.Action is Intent.ActionBootCompleted or Intent.ActionMyPackageReplaced;
		bool wake = false;

		Change(() =>
		{
			DateTimeOffset now = DateTimeOffset.UtcNow;

			if (!(_wakeAt <= now)) return;

			// Android 15 starts no data-sync service from the boot broadcast, but does from an alarm.
			wake = !restarted;
			_wakeAt = now + (restarted ? TimeSpan.FromSeconds(15) : TryAgain);
		});

		if (!wake) return;

		// First of all: only while the alarm is being delivered may the service start from the background.
		JourneyTrackingForegroundService.TryStart();

		PendingResult? pending = GoAsync();

		_ = Task.Run(
			async () =>
			{
				try
				{
					await LookAsync().WaitAsync(Deadline).ConfigureAwait(false);
				}
				catch (TimeoutException) { }
				catch (Exception ex) { DiagnosticLog.Write($"[Tracking] wake failed: {ex.Message}"); }
				finally
				{
					pending?.Finish();
				}
			});
	}

	private static async Task LookAsync()
	{
		try
		{
			IServiceProvider? services = IPlatformApplication.Current?.Services;

			// A fresh process has no tracker yet: resolving it attaches it to the bridge.
			_ = services?.GetService<IJourneyTracker>();

			if (services?.GetService<TrackingCallbackBridge>() is { } bridge) await bridge.WokenAsync().ConfigureAwait(false);
		}
		finally
		{
			// Nothing to follow after all.
			if (!AndroidTrackingRuntime.IsWanted) JourneyTrackingForegroundService.Stop();
		}
	}

	private static void RaiseDue()
	{
		DateTimeOffset now = DateTimeOffset.UtcNow;

		foreach (PlannedAlert due in _alerts!.Where(item => item.At <= now).OrderBy(item => item.At).ToList())
		{
			_alerts!.Remove(due);

			if (now - due.At <= StillUseful)
			{
				LiveJourneyNotification.ShowAlert(due.Alert.PlanId, due.Alert.Kind, due.Alert.Title, due.Alert.Text, due.Alert.Gentle);
			}

			DiagnosticLog.Write($"[NOTIFY] planned alert {due.Alert.Kind}, {(now - due.At).TotalSeconds:F0} s after its time");
		}
	}

	private static void Arm()
	{
		Context context = global::Android.App.Application.Context;

		if (context.GetSystemService(Context.AlarmService) is not AlarmManager alarms) return;

		PendingIntent intent =
			PendingIntent.GetBroadcast(context, RequestCode, new Intent(context, typeof(JourneyAlarms)),
				PendingIntentFlags.UpdateCurrent | PendingIntentFlags.Immutable)!;

		DateTimeOffset? next = _wakeAt;

		foreach (PlannedAlert item in _alerts!)
		{
			if (!(next <= item.At)) next = item.At;
		}

		if (next is not { } at)
		{
			alarms.Cancel(intent);

			return;
		}

		long moment = at.ToUnixTimeMilliseconds();

		if (OperatingSystem.IsAndroidVersionAtLeast(31) && !alarms.CanScheduleExactAlarms())
		{
			alarms.SetAndAllowWhileIdle(AlarmType.RtcWakeup, moment, intent);
		}
		else
		{
			alarms.SetExactAndAllowWhileIdle(AlarmType.RtcWakeup, moment, intent);
		}
	}

	private static void Load()
	{
		if (_alerts is not null) return;

		_alerts = [];

		try
		{
			if (Preferences.Default.Get(StoreKey, string.Empty) is not { Length: > 0 } stored || JsonNode.Parse(stored) is not JsonObject root) return;

			_wakeAt = root["wake"]?.GetValue<long>() is { } wake ? DateTimeOffset.FromUnixTimeSeconds(wake) : null;

			foreach (JsonNode? node in root["alerts"] as JsonArray ?? [])
			{
				if (node is not JsonObject item) continue;

				_alerts.Add(
					new PlannedAlert(
						new JourneyAlert(item["plan"]!.GetValue<string>(), (JourneyAlertKind)item["kind"]!.GetValue<int>(),
							item["title"]!.GetValue<string>(), item["text"]!.GetValue<string>(), item["gentle"]!.GetValue<bool>()),
						item["part"]!.GetValue<int>(), DateTimeOffset.FromUnixTimeSeconds(item["at"]!.GetValue<long>())));
			}
		}
		catch (Exception ex) { DiagnosticLog.Write($"[NOTIFY] planned alerts unreadable: {ex.Message}"); }
	}

	private static void Keep()
	{
		JsonArray alerts = [];

		foreach (PlannedAlert item in _alerts!)
		{
			alerts.Add((JsonNode)new JsonObject
			{
				["plan"] = item.Alert.PlanId,
				["kind"] = (int)item.Alert.Kind,
				["title"] = item.Alert.Title,
				["text"] = item.Alert.Text,
				["gentle"] = item.Alert.Gentle,
				["part"] = item.Part,
				["at"] = item.At.ToUnixTimeSeconds()
			});
		}

		Preferences.Default.Set(StoreKey, new JsonObject { ["wake"] = _wakeAt?.ToUnixTimeSeconds(), ["alerts"] = alerts }.ToJsonString());
	}
}
