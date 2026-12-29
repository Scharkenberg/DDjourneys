using Android.App;
using Android.Content;
using Android.Graphics.Drawables;
using Android.Service.Notification;
using DDjourneys.Core.Diagnostics;
using DDjourneys.Core.Tracking;
using DDjourneys.Core.Tracking.Live;
using DDjourneys.Localization;
using DDjourneys.Tracking.Schutzengel;

namespace DDjourneys.Platforms.Android.LiveJourney;

/// <summary>
/// Builds and posts the notifications. The live notification uses the Android 16 progress style
/// and asks to be promoted to a live update; older versions get the same content as plain text.
/// </summary>
internal static class LiveJourneyNotification
{
	private const string LiveChannelId = "live-journey";
	private const string AlertChannelId = "journey-alerts";

	/// <summary>Id of the foreground service notification, which is also the live notification.</summary>
	public const int LiveNotificationId = 7314;

	/// <summary>
	/// Group of the alerts only: in a group the live notification could be folded away behind the summary.
	/// </summary>
	private const string GroupKey = "dd.journey.alerts";

	/// <summary>Id of the alert stack summary; only posted while two or more alerts are visible.</summary>
	private const int SummaryNotificationId = 7315;

	/// <summary>With more the oldest are removed.</summary>
	private const int MaxAlerts = 8;

	private const string StatusIconName = "ic_stat_journey";

	// The app's accent (colors.xml), so the notification reads as part of the app.
	private static readonly global::Android.Graphics.Color AccentColor =
		global::Android.Graphics.Color.Rgb(11, 110, 138);

	private static readonly global::Android.Graphics.Color ChangeColor =
		global::Android.Graphics.Color.Rgb(217, 119, 6);

	private static readonly global::Android.Graphics.Color ArrivedColor =
		global::Android.Graphics.Color.Rgb(22, 163, 74);

	private static readonly global::Android.Graphics.Color RiskColor =
		global::Android.Graphics.Color.Rgb(220, 38, 38);

	private static readonly global::Android.Graphics.Color WalkColor =
		global::Android.Graphics.Color.Rgb(150, 156, 168);

	private static readonly global::Android.Graphics.Color PointColor =
		global::Android.Graphics.Color.Rgb(70, 76, 88);

	private static readonly Lock Gate = new();

	private static Notification? _last;
	private static LiveJourneyContent? _content;

	/// <summary>A summary of the alert stack stands (as far as this process knows).</summary>
	private static volatile bool _summaryShown;

	/// <summary>The notification most recently built for the live slot; used when the service starts.</summary>
	public static Notification? Last
	{
		get
		{
			lock (Gate)
			{
				return _last;
			}
		}
	}

	private static Context Context => global::Android.App.Application.Context;

	private static NotificationManager? Manager =>
		Context.GetSystemService(Context.NotificationService) as NotificationManager;

	private static TrackingStrings Strings => LocalizationService.Current.CurrentStrings.Tracking;

	// ----- Live notification -----

	public static void Show(LiveJourneyContent content)
	{
		try
		{
			Notification notification = Build(content);

			lock (Gate)
			{
				_last = notification;
				_content = content;
			}

			Manager?.Notify(LiveNotificationId, notification);

			// Alerts swiped away since may have left the summary without children.
			if (_summaryShown)
			{
				RefreshSummary();
			}
		}
		catch (Java.Lang.SecurityException)
		{
			// Notification permission denied: tracking continues silently.
		}
	}

	/// <summary>Nothing updates the live notification any more: it stays as an ordinary one that says how old it is.</summary>
	public static void Leave()
	{
		LiveJourneyContent? content;

		lock (Gate)
		{
			content = _content;
		}

		if (content is null) return;

		Show(content with
		{
			Ongoing = false,
			SubText = string.Format(System.Globalization.CultureInfo.CurrentCulture, Strings.AsOf, Support.Format.Time(DateTimeOffset.UtcNow))
		});
	}

	public static Notification BuildFallback() => Build(SchutzengelLiveContent.Monitoring(Strings));

	public static void Dismiss()
	{
		lock (Gate)
		{
			_last = null;
			_content = null;
		}

		Manager?.Cancel(LiveNotificationId);

		RefreshSummary();
	}

	public static Notification Build(LiveJourneyContent content)
	{
		Context context = Context;

		EnsureChannels();

		Notification.Builder builder =
			OperatingSystem.IsAndroidVersionAtLeast(26)
				? new Notification.Builder(context, LiveChannelId)
				: new Notification.Builder(context);

		builder.SetSmallIcon(AndroidResources.Drawable(context, StatusIconName))!
			.SetColor(PhaseColor(content.Phase))!.SetContentTitle(content.Title)!
			.SetContentText(content.Text)!.SetOngoing(content.Ongoing)!.SetOnlyAlertOnce(true)!
			.SetAutoCancel(!content.Ongoing)!.SetCategory(Notification.CategoryProgress)!
			.SetVisibility(NotificationVisibility.Public)!.SetSortKey("0")!.SetShowWhen(false)!
			.SetContentIntent(OpenAppIntent(context, content.PlanId));

		if (content.SubText is { Length: > 0 } sub)
		{
			builder.SetSubText(sub);
		}

		if (content.PlanId.Length > 0)
		{
			builder.SetDeleteIntent(BroadcastIntent(context, TrackingActions.Dismissed, content.PlanId));

			if (content.Ongoing)
			{
				builder.AddAction(CreateAction(context, Strings.Pause, global::Android.Resource.Drawable.IcMediaPause,
					BroadcastIntent(context, TrackingActions.Pause, content.PlanId)));

				builder.AddAction(CreateAction(context, Strings.NotifActionStop, global::Android.Resource.Drawable.IcMenuCloseClearCancel,
					BroadcastIntent(context, TrackingActions.Stop, content.PlanId)));

				if (content.Phase == TrackingPhase.AtRisk) builder.AddAction(ReplanAction(context, content.PlanId));
			}
		}

		if (OperatingSystem.IsAndroidVersionAtLeast(36))
		{
			ApplyLiveUpdate(builder, context, content);
		}
		else
		{
			ApplyClassicProgress(builder, content);
		}

		return builder.Build()!;
	}

	/// <summary>Before Android 16: a real progress bar and a system-driven countdown to the next event.</summary>
	private static void ApplyClassicProgress(Notification.Builder builder, LiveJourneyContent content)
	{
		builder.SetStyle(new Notification.BigTextStyle().BigText(content.Text));

		int total = content.Segments.Sum();

		if (total > 0)
		{
			builder.SetProgress(total, Math.Clamp(content.Position, 0, total), false);
		}

		ApplyCountdown(builder, content);
	}

	/// <summary>
	/// The system counts down to the next event (board, get off) by itself - no update per minute. On Android 16
	/// the same countdown is what the status bar chip of a live update shows while no short text is set.
	/// </summary>
	private static void ApplyCountdown(Notification.Builder builder, LiveJourneyContent content)
	{
		if (content.When is { } when && when > DateTimeOffset.UtcNow)
		{
			builder.SetWhen(when.ToUnixTimeMilliseconds())!.SetShowWhen(true)!.SetUsesChronometer(true)!
				.SetChronometerCountDown(true);
		}
	}

	/// <summary>Puts an alert into the alert group; the summary itself stays silent.</summary>
	private static void ApplyGroup(Notification.Builder builder, bool summary = false)
	{
		builder.SetGroup(GroupKey);

		if (summary)
		{
			builder.SetGroupSummary(true);
		}

		if (OperatingSystem.IsAndroidVersionAtLeast(26))
		{
			builder.SetGroupAlertBehavior(NotificationGroupAlertBehavior.Children);
		}
	}

	private static global::Android.Graphics.Color PhaseColor(TrackingPhase phase) =>
		phase switch
		{
			TrackingPhase.AtRisk or TrackingPhase.Cancelled => RiskColor,
			TrackingPhase.AtInterchange => ChangeColor,
			TrackingPhase.Arrived => ArrivedColor,
			_ => AccentColor
		};

	[System.Runtime.Versioning.SupportedOSPlatform("android36.0")]
	private static void ApplyLiveUpdate(Notification.Builder builder, Context context, LiveJourneyContent content)
	{
		// Promotion to a live update needs the 36.1 platform; 36.0 shows the same notification as a normal ongoing one.
		if (content.Ongoing && OperatingSystem.IsAndroidVersionAtLeast(36, 1))
		{
			RequestPromotion(builder);
		}

		if (content.ShortText is { Length: > 0 } shortText)
		{
			builder.SetShortCriticalText(shortText);
		}

		if (content.Segments.Count > 0)
		{
			builder.SetStyle(CreateProgressStyle(context, content));
		}
		else
		{
			builder.SetStyle(new Notification.BigTextStyle().BigText(content.Text));
		}

		ApplyCountdown(builder, content);
	}

	[System.Runtime.Versioning.SupportedOSPlatform("android36.1")]
	private static void RequestPromotion(Notification.Builder builder) =>
		builder.SetRequestPromotedOngoing(true);

	[System.Runtime.Versioning.SupportedOSPlatform("android36.0")]
	private static Notification.ProgressStyle CreateProgressStyle(Context context, LiveJourneyContent content)
	{
		var style = new Notification.ProgressStyle();

		int total = content.Segments.Sum();
		bool risk = content.Phase is TrackingPhase.AtRisk;

		int boundary = 0;

		for (int i = 0; i < content.Segments.Count; i++)
		{
			bool individual = i < content.Individual.Count && content.Individual[i];

			style.AddProgressSegment(
				new Notification.ProgressStyle.Segment(content.Segments[i])
					.SetColor(individual ? WalkColor : risk ? RiskColor : AccentColor));

			boundary += content.Segments[i];

			if (i < content.Segments.Count - 1 && boundary > 0 && boundary < total)
			{
				style.AddProgressPoint(new Notification.ProgressStyle.Point(boundary).SetColor(PointColor));
			}
		}

		style.SetProgress(Math.Clamp(content.Position, 0, total));

		Icon stop = Icon.CreateWithResource(context, AndroidResources.Drawable(context, "ic_live_stop"));

		style.SetProgressTrackerIcon(Icon.CreateWithResource(context, AndroidResources.Drawable(context, StatusIconName)));
		style.SetProgressStartIcon(stop);
		style.SetProgressEndIcon(stop);

		return style;
	}

	// ----- Alerts -----

	/// <summary>A heads-up notification for one event; replaces an earlier alert of the same kind.</summary>
	public static void ShowAlert(string planId, JourneyAlertKind kind, string title, string text, bool gentle = false)
	{
		try
		{
			Context context = Context;

			EnsureChannels();

			// The live channel has low importance and no sound.
			bool silent = kind is JourneyAlertKind.Arrived || gentle;

			Notification.Builder builder =
				OperatingSystem.IsAndroidVersionAtLeast(26)
					? new Notification.Builder(context, silent ? LiveChannelId : AlertChannelId)
					: new Notification.Builder(context);

			global::Android.Graphics.Color color =
				kind switch
				{
					JourneyAlertKind.Problem => RiskColor,
					JourneyAlertKind.Change => ChangeColor,
					JourneyAlertKind.Arrived or JourneyAlertKind.GetOff => ArrivedColor,
					_ => AccentColor
				};

			builder
				.SetSmallIcon(AndroidResources.Drawable(context, StatusIconName))!
				.SetColor(color)!.SetContentTitle(title)!.SetContentText(text)!
				.SetStyle(new Notification.BigTextStyle().BigText(text))!.SetAutoCancel(true)!
				.SetShowWhen(true)!.SetWhen(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds())!
				.SetVisibility(NotificationVisibility.Public)!
				.SetSortKey(kind is JourneyAlertKind.Problem ? "1" : "2")!
				.SetCategory(silent ? Notification.CategoryStatus : Notification.CategoryEvent)!
				.SetContentIntent(OpenAppIntent(context, planId));

			ApplyGroup(builder);

			if (kind == JourneyAlertKind.Problem) builder.AddAction(ReplanAction(context, planId));

			Manager?.Notify(AlertId(planId, kind), builder.Build());

			RefreshSummary();
		}
		catch (Java.Lang.SecurityException) { }
	}

	/// <summary>Removes the alerts of a plan, or only those of one kind.</summary>
	public static void ClearAlerts(string planId, JourneyAlertKind? only = null)
	{
		if (Manager is not { } manager) return;

		foreach (JourneyAlertKind kind in Enum.GetValues<JourneyAlertKind>())
		{
			if (only is null || only == kind) manager.Cancel(AlertId(planId, kind));
		}

		RefreshSummary();
	}

	/// <summary>
	/// Keeps the alert stack in step: with two or more alerts the system shows one expandable stack,
	/// with fewer the summary is removed again. The live notification is never part of it.
	/// </summary>
	private static void RefreshSummary()
	{
		try
		{
			if (Manager is not { } manager) return;

			List<StatusBarNotification> alerts = [];

			foreach (StatusBarNotification item in manager.GetActiveNotifications() ?? [])
			{
				if (item.Id != SummaryNotificationId && item.Notification?.Group == GroupKey)
				{
					alerts.Add(item);
				}
			}

			// Alerts never pile up without bound (the system caps an app's notifications, oldest first).
			foreach (StatusBarNotification stale in alerts.OrderByDescending(item => item.PostTime).Skip(MaxAlerts).ToList())
			{
				manager.Cancel(stale.Id);
				alerts.Remove(stale);
			}

			if (alerts.Count < 2)
			{
				manager.Cancel(SummaryNotificationId);
				_summaryShown = false;

				return;
			}

			Context context = Context;

			Notification.Builder builder =
				OperatingSystem.IsAndroidVersionAtLeast(26)
					? new Notification.Builder(context, AlertChannelId)
					: new Notification.Builder(context);

			builder
				.SetSmallIcon(AndroidResources.Drawable(context, StatusIconName))!
				.SetColor(AccentColor)!.SetContentTitle(AppInfo.Current.Name)!.SetContentText(Strings.ChannelAlerts)!
				.SetOnlyAlertOnce(true)!.SetAutoCancel(true)!.SetShowWhen(false)!
				.SetContentIntent(OpenAppIntent(context, string.Empty));

			ApplyGroup(builder, summary: true);

			manager.Notify(SummaryNotificationId, builder.Build());
			_summaryShown = true;
		}
		catch (Exception ex)
		{
			DiagnosticLog.Write($"[SCHUTZENGEL] Notification summary not updated: {ex.Message}");
		}
	}

	/// <summary>Eight ids per plan: one per alert kind, with room for more.</summary>
	private static int AlertId(string planId, JourneyAlertKind kind) => 20000 + (int)((Hash(planId) & 0xFFFFu) * 8u + (uint)kind);

	/// <summary>FNV-1a: the same in every process, unlike string.GetHashCode.</summary>
	private static uint Hash(string text)
	{
		uint hash = 2166136261;

		foreach (char c in text) hash = (hash ^ c) * 16777619;

		return hash;
	}

	// ----- Plumbing -----

	private static void EnsureChannels()
	{
		if (!OperatingSystem.IsAndroidVersionAtLeast(26) || Manager is not { } manager) return;

		TrackingStrings strings = Strings;

		manager.CreateNotificationChannel(
			new NotificationChannel(LiveChannelId, strings.ChannelLive, NotificationImportance.Low));

		manager.CreateNotificationChannel(
			new NotificationChannel(AlertChannelId, strings.ChannelAlerts, NotificationImportance.High));
	}

	/// <summary>Opens the app on the followed journey; without a plan just the app.</summary>
	private static PendingIntent? OpenAppIntent(Context context, string planId)
	{
		if (planId.Length > 0) return ActivityIntent(context, TrackingActions.Open, planId);

		if (context.PackageManager?.GetLaunchIntentForPackage(context.PackageName!) is not { } launch) return null;

		launch.SetFlags(ActivityFlags.NewTask | ActivityFlags.ResetTaskIfNeeded);

		return PendingIntent.GetActivity(context, 0, launch, PendingIntentFlags.UpdateCurrent | PendingIntentFlags.Immutable);
	}

	/// <summary>
	/// Starts the activity itself: Android 12+ lets no notification receiver start one. SingleTop + ClearTop: a running
	/// instance gets it in OnNewIntent.
	/// </summary>
	private static PendingIntent ActivityIntent(Context context, string action, string planId)
	{
		Intent target =
			new Intent(context, typeof(MainActivity)).SetAction(action)!.PutExtra(TrackingActions.PlanIdKey, planId)!
				.SetFlags(ActivityFlags.NewTask | ActivityFlags.SingleTop | ActivityFlags.ClearTop)!;

		return PendingIntent.GetActivity(context, RequestCode(action, planId), target,
			PendingIntentFlags.UpdateCurrent | PendingIntentFlags.Immutable)!;
	}

	private static PendingIntent BroadcastIntent(Context context, string action, string planId)
	{
		Intent intent =
			new Intent(context, typeof(JourneyNotificationActionReceiver)).SetAction(action)!
				.SetPackage(context.PackageName)!.PutExtra(TrackingActions.PlanIdKey, planId)!;

		return PendingIntent.GetBroadcast(context, RequestCode(action, planId), intent,
			PendingIntentFlags.UpdateCurrent | PendingIntentFlags.Immutable)!;
	}

	/// <summary>The search for another way.</summary>
	private static Notification.Action ReplanAction(Context context, string planId) =>
		CreateAction(context, Strings.Replan, global::Android.Resource.Drawable.IcMenuSearch,
			ActivityIntent(context, TrackingActions.Replan, planId));

	private static Notification.Action CreateAction(Context context, string label, int icon, PendingIntent intent) =>
		new Notification.Action.Builder(Icon.CreateWithResource(context, icon), label, intent).Build()!;

	private static int RequestCode(string action, string planId) => (int)(Hash(action + "|" + planId) & 0x7FFFFFFF);
}
