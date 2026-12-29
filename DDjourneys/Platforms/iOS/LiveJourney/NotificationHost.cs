using DDjourneys.Contract;
using DDjourneys.Core.Diagnostics;
using DDjourneys.Core.Tracking;
using DDjourneys.Core.Tracking.Live;
using DDjourneys.Localization;
using DDjourneys.Tracking;
using Foundation;
using UserNotifications;

namespace DDjourneys.Platforms.iOS.LiveJourney;

/// <summary>Posts the app's local notifications and takes their taps and buttons (also those that start the app).</summary>
internal static class NotificationHost
{
	public const string Live = "live";
	public const string Running = "journey.running";
	public const string Paused = "journey.paused";
	public const string Problem = "journey.problem";

	private const string LinkKey = "link";

	private static readonly Router Taps = new();

	private static UNUserNotificationCenter Center => UNUserNotificationCenter.Current;

	/// <summary>Before the launch is over, or the tap that started the app is lost.</summary>
	public static void Register()
	{
		Center.Delegate = Taps;

		// A live notification of a process that has ended is old news; the tracker shows a new one.
		Center.RemoveDeliveredNotifications([Live]);
	}

	/// <summary>Posts or replaces (same <paramref name="id"/>) a notification, now or <paramref name="at"/> a later time.</summary>
	/// <param name="quiet">No banner, no sound, only in the list.</param>
	/// <param name="silent">A banner without a sound.</param>
	public static void Post(string id, string title, string body, string? category = null, string? planId = null, string? link = null,
		bool quiet = false, bool silent = false, DateTimeOffset? at = null)
	{
		// The buttons follow the language of the app.
		SetCategories();

		var content =
			new UNMutableNotificationContent
			{
				Title = title,
				Body = body,
				ThreadIdentifier = planId ?? id,
				InterruptionLevel = quiet ? UNNotificationInterruptionLevel.Passive2 : UNNotificationInterruptionLevel.Active2,
				Sound = quiet || silent ? null : UNNotificationSound.Default
			};

		if (category is not null) content.CategoryIdentifier = category;

		var info = new NSMutableDictionary();

		if (planId is not null) info[(NSString)TrackingActions.PlanIdKey] = (NSString)planId;
		if (link is not null) info[(NSString)LinkKey] = (NSString)link;

		content.UserInfo = info;

		// The system keeps the appointment itself, also while the app is suspended or has ended.
		UNNotificationTrigger? trigger =
			at is { } moment
				? UNTimeIntervalNotificationTrigger.CreateTrigger(Math.Max(1, (moment - DateTimeOffset.UtcNow).TotalSeconds), false)
				: null;

		Center.AddNotificationRequest(UNNotificationRequest.FromIdentifier(id, content, trigger),
			static error => { if (error is not null) DiagnosticLog.Write($"[NOTIFY] {error.LocalizedDescription}"); });
	}

	public static void Remove(params string[] ids)
	{
		Center.RemovePendingNotificationRequests(ids);
		Center.RemoveDeliveredNotifications(ids);
	}

	/// <summary>Takes what has been delivered off the lock screen and out of the notification centre.</summary>
	public static void RemoveDelivered(Func<string, bool> which) =>
		Center.GetDeliveredNotifications(
			shown =>
			{
				string[] ids = [.. shown.Select(item => item.Request.Identifier).Where(which)];

				if (ids.Length > 0) Center.RemoveDeliveredNotifications(ids);
			});

	/// <summary>Takes back what is still to come; what has been delivered stays.</summary>
	public static void CallOff(params string[] ids) => Center.RemovePendingNotificationRequests(ids);

	/// <summary>Takes back every request to come whose id starts with <paramref name="prefix"/> and is not in <paramref name="keep"/>.</summary>
	public static void CallOffOthers(string prefix, IReadOnlySet<string> keep) =>
		Center.GetPendingNotificationRequests(
			requests =>
			{
				string[] others =
					[.. requests.Select(request => request.Identifier)
						.Where(id => id.StartsWith(prefix, StringComparison.Ordinal) && !keep.Contains(id))];

				if (others.Length > 0) CallOff(others);
			});

	private static string _categories = string.Empty;

	private static void SetCategories()
	{
		TrackingStrings strings = LocalizationService.Current.CurrentStrings.Tracking;
		string signature = $"{strings.Pause}|{strings.Resume}|{strings.NotifActionStop}|{strings.Replan}";

		if (_categories == signature) return;

		_categories = signature;

		static UNNotificationAction Action(string id, string title, UNNotificationActionOptions options = UNNotificationActionOptions.None) =>
			UNNotificationAction.FromIdentifier(id, title, options);

		static UNNotificationCategory Category(string id, params UNNotificationAction[] actions) =>
			UNNotificationCategory.FromIdentifier(id, actions, [], UNNotificationCategoryOptions.CustomDismissAction);

		UNNotificationAction stop = Action(TrackingActions.Stop, strings.NotifActionStop, UNNotificationActionOptions.Destructive);

		Center.SetNotificationCategories(
			new NSSet<UNNotificationCategory>(
				Category(Running, Action(TrackingActions.Pause, strings.Pause), stop),
				Category(Paused, Action(TrackingActions.Resume, strings.Resume), stop),
				Category(Problem, Action(TrackingActions.Replan, strings.Replan, UNNotificationActionOptions.Foreground))));
	}

	private sealed class Router : UNUserNotificationCenterDelegate
	{
		public override void WillPresentNotification(UNUserNotificationCenter center, UNNotification notification,
			Action<UNNotificationPresentationOptions> completionHandler) =>
			// The app is in front: what is quiet goes to the list, an alert shows as it would outside.
			completionHandler(
				notification.Request.Content.InterruptionLevel == UNNotificationInterruptionLevel.Passive2
					? UNNotificationPresentationOptions.List
					: UNNotificationPresentationOptions.List | UNNotificationPresentationOptions.Banner | UNNotificationPresentationOptions.Sound);

		public override void DidReceiveNotificationResponse(UNUserNotificationCenter center, UNNotificationResponse response,
			Action completionHandler)
		{
			NSDictionary info = response.Notification.Request.Content.UserInfo;
			string? link = (info[(NSString)LinkKey] as NSString)?.ToString();
			string planId = (info[(NSString)TrackingActions.PlanIdKey] as NSString)?.ToString() ?? string.Empty;
			string action = response.ActionIdentifier;
			bool dismissed = response.IsDismissAction;

			if (response.IsDefaultAction)
			{
				if (link is not null)
				{
					ContractEntry.SubmitUri(link);
				}
				else if (IosLifecycle.Service<TrackedJourneyNavigator>() is { } navigator)
				{
					navigator.Request(planId);
					_ = navigator.DeliverAsync();
				}

				completionHandler();
			}
			else if (planId.Length > 0 && (!dismissed || response.Notification.Request.Identifier == Live))
			{
				_ = HandleAsync(dismissed ? TrackingActions.Dismissed : action, planId, completionHandler);
			}
			else
			{
				completionHandler();
			}
		}

		/// <summary>iOS keeps the app running until it is told that the action is done, and ends one that takes too long.</summary>
		private static async Task HandleAsync(string action, string planId, Action done)
		{
			try
			{
				await Task.Run(
					async () =>
					{
						// Resolving the tracker creates it (and attaches it to the bridge) when the tap started the app.
						_ = IosLifecycle.Service<IJourneyTracker>();

						if (IosLifecycle.Service<TrackingCallbackBridge>() is { } bridge)
						{
							await bridge.HandleActionAsync(action, planId).WaitAsync(TimeSpan.FromSeconds(8)).ConfigureAwait(false);
						}
					});
			}
			catch (Exception ex) { DiagnosticLog.Write($"[NOTIFY] '{action}' failed: {ex.Message}"); }
			finally
			{
				MainThread.BeginInvokeOnMainThread(done);
			}
		}
	}
}
