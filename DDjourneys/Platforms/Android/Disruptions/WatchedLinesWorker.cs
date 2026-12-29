using Android.Content;
using DDjourneys.Core.Diagnostics;
using DDjourneys.Support;
using AndroidX.Work;
using WorkResult = AndroidX.Work.ListenableWorker.Result;

namespace DDjourneys.Platforms.Android.Disruptions;

/// <summary>
/// The periodic background check of the watched lines (<see cref="WatchedLinesCheck"/>); what changed becomes one
/// notification (<see cref="WatchedLineNotification"/>). A failure lets WorkManager retry with its own backoff. Scheduled
/// and cancelled by <see cref="WatchedLinesScheduling"/>, which also drops the work when the list is empty.
/// </summary>
internal sealed class WatchedLinesWorker(Context context,
	WorkerParameters parameters) : Worker(context, parameters)
{
	private readonly CancellationTokenSource _stopped = new();

	/// <summary>The network went or the time is up: the request under way ends with it.</summary>
	public override void OnStopped()
	{
		base.OnStopped();
		_stopped.Cancel();
	}

	public override WorkResult DoWork()
	{
		if (IsStopped) return WorkResult.InvokeSuccess()!;

		try
		{
			if (WatchedLinesCheck.RunAsync(_stopped.Token).GetAwaiter().GetResult() is { } news) WatchedLineNotification.Show(news);

			return WorkResult.InvokeSuccess()!;
		}
		catch (OperationCanceledException)
		{
			return WorkResult.InvokeRetry()!;
		}
		catch (Exception ex)
		{
			DiagnosticLog.Write($"Checking the watched lines in the background failed: {ex.Message}");

			return WorkResult.InvokeRetry()!;
		}
	}
}
