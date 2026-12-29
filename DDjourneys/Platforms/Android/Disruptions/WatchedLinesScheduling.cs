using AndroidX.Work;
using DDjourneys.Core.Diagnostics;
using DDjourneys.Support;

namespace DDjourneys.Platforms.Android.Disruptions;

/// <summary>
/// The periodic check of the watched lines: unique work every quarter of an hour (WorkManager's minimum) while the device is
/// connected and at least one line is watched. <c>Keep</c>: an app start must not push the next run out.
/// </summary>
internal static class WatchedLinesScheduling
{
	private const string UniqueName = "dd.watchedlines.check";

	/// <summary>WorkManager's minimum periodic interval.</summary>
	private static readonly TimeSpan Interval = TimeSpan.FromMinutes(15);

	/// <summary>Follows the watch list; once per process.</summary>
	public static void Attach()
	{
		int watched = WatchedLines.Load().Count;

		WatchedLines.Changed += (_, _) =>
		{
			bool wasEmpty = watched == 0;

			watched = WatchedLines.Load().Count;
			_ = Task.Run(Sync);

			// A star is asked for so that the phone says something: the first one asks for the permission, no later one.
			if (wasEmpty) _ = new LiveJourney.AndroidNotificationAccess().RequestAsync();
		};

		if (watched > 0) _ = Task.Run(Sync);
	}

	/// <summary>Schedules the check while the list is non-empty and cancels it when it is empty.</summary>
	private static void Sync()
	{
		try
		{
			WorkManager manager = WorkManager.GetInstance(global::Android.App.Application.Context);

			if (WatchedLines.Load().Count == 0)
			{
				manager.CancelUniqueWork(UniqueName);

				return;
			}

			PeriodicWorkRequest request =
				new PeriodicWorkRequest.Builder(typeof(WatchedLinesWorker), Interval)
					.SetConstraints(
						new Constraints.Builder().SetRequiredNetworkType(NetworkType.Connected!).Build())
					.Build();

			manager.EnqueueUniquePeriodicWork(UniqueName, ExistingPeriodicWorkPolicy.Keep!, request);
		}
		catch (Exception ex)
		{
			DiagnosticLog.Write($"Scheduling the check of the watched lines failed: {ex.Message}");
		}
	}
}
