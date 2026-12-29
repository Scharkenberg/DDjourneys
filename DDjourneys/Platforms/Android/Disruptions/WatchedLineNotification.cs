using Android.App;
using Android.Content;
using DDjourneys.Core.Contract;
using DDjourneys.Localization;

namespace DDjourneys.Platforms.Android.Disruptions;

/// <summary>
/// The notification of the watched lines' background check: one slot on a channel of its own, replaced by the next change.
/// A tap opens the disruptions page through the contract's link.
/// </summary>
internal static class WatchedLineNotification
{
	private const string ChannelId = "watched-lines";

	private const int NotificationId = 7316;

	/// <summary>Shows the change: the one line that moved on, or the list when several did.</summary>
	public static void Show(string text)
	{
		Context context = global::Android.App.Application.Context;
		string title = LocalizationService.Current.CurrentStrings.WatchedLines.YourLinesTitle;

		if (context.GetSystemService(Context.NotificationService) is not NotificationManager manager) return;

		try
		{
			if (OperatingSystem.IsAndroidVersionAtLeast(26))
			{
				manager.CreateNotificationChannel(new NotificationChannel(ChannelId, title, NotificationImportance.Default));
			}

			Notification.Builder builder =
				OperatingSystem.IsAndroidVersionAtLeast(26)
					? new Notification.Builder(context, ChannelId)
					: new Notification.Builder(context);

			builder
				.SetSmallIcon(AndroidResources.Drawable(context, "ic_stat_journey"))!
				.SetContentTitle(title)!
				.SetContentText(text)!.SetStyle(new Notification.BigTextStyle().BigText(text))!
				.SetAutoCancel(true)!.SetShowWhen(true)!
				.SetWhen(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds())!
				.SetVisibility(NotificationVisibility.Public)!.SetCategory(Notification.CategoryEvent)!
				.SetContentIntent(OpenDisruptionsIntent(context));

			manager.Notify(NotificationId, builder.Build()!);
		}
		catch (Java.Lang.SecurityException)
		{
			// Notification permission denied (Android 13+; only the tracking flow asks for it): the check itself stays.
		}
	}

	private static PendingIntent OpenDisruptionsIntent(Context context)
	{
		Intent target =
			new Intent(context, typeof(MainActivity))
				.SetAction(Intent.ActionView)!
				.SetData(global::Android.Net.Uri.Parse(ContractLinks.Disruptions().ToString()))!
				.SetFlags(ActivityFlags.NewTask | ActivityFlags.SingleTop | ActivityFlags.ClearTop)!;

		return PendingIntent.GetActivity(context, 0, target,
			PendingIntentFlags.UpdateCurrent | PendingIntentFlags.Immutable)!;
	}
}
