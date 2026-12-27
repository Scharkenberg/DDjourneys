using BackgroundTasks;
using DDjourneys.Core.Contract;
using DDjourneys.Core.Diagnostics;
using DDjourneys.Localization;
using DDjourneys.Platforms.iOS.LiveJourney;
using DDjourneys.Support;
using Foundation;

namespace DDjourneys.Platforms.iOS;

/// <summary>
/// The background check of the watched lines (Android: WorkManager). iOS decides when it runs, from how often the app is
/// used; a quarter of an hour is the earliest. Asked for only while a line is watched.
/// </summary>
internal static class WatchedLinesTask
{
	// Also in Info.plist (BGTaskSchedulerPermittedIdentifiers).
	private const string Identifier = "dev.Scharkenberg.DDjourneys.watchedlines";

	/// <summary>Before the launch is over: iOS takes no handler later.</summary>
	public static void Register()
	{
		if (BGTaskScheduler.Shared.Register(Identifier, null, Run)) WatchedLines.Changed += (_, _) => Sync();
		else DiagnosticLog.Write("[Watched lines] the background check could not be registered");
	}

	/// <summary>Asks for the next run while lines are watched, and takes the wish back when none is.</summary>
	public static void Sync()
	{
		try
		{
			if (WatchedLines.Load().Count == 0)
			{
				BGTaskScheduler.Shared.Cancel(Identifier);

				return;
			}

			var request = new BGAppRefreshTaskRequest(Identifier) { EarliestBeginDate = NSDate.FromTimeIntervalSinceNow(15 * 60) };

			if (OperatingSystem.IsIOSVersionAtLeast(27))
			{
				BGTaskScheduler.Shared.Submit(request, LogRefusal);
			}
			else if (!BGTaskScheduler.Shared.Submit(request, out NSError? error))
			{
				LogRefusal(error);
			}
		}
		catch (Exception ex) { DiagnosticLog.Write($"[Watched lines] scheduling failed: {ex.Message}"); }
	}

	private static void LogRefusal(NSError? error)
	{
		if (error is not null) DiagnosticLog.Write($"[Watched lines] no background check: {error.LocalizedDescription}");
	}

	private static async void Run(BGTask task)
	{
		// One request is one run: the next is asked for first, whatever becomes of this one.
		Sync();

		using var limit = new CancellationTokenSource();
		bool done = false;

		task.ExpirationHandler = limit.Cancel;

		try
		{
			if (await WatchedLinesCheck.RunAsync(limit.Token).ConfigureAwait(false) is { } news)
			{
				NotificationHost.Post("watched-lines", LocalizationService.Current.CurrentStrings.WatchedLines.YourLinesTitle, news,
					link: ContractLinks.Disruptions().OriginalString);
			}

			done = true;
		}
		catch (Exception ex) { DiagnosticLog.Write($"Checking the watched lines in the background failed: {ex.Message}"); }

		task.ExpirationHandler = null;
		task.SetTaskCompleted(done);
	}
}
