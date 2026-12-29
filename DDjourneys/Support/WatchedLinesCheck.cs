using System.Globalization;
using DDjourneys.Core.Diagnostics;
using DDjourneys.Core.Providers;
using DDjourneys.Core.Services;
using DDjourneys.Localization;

namespace DDjourneys.Support;

/// <summary>
/// One pass of the watched lines' background check, for whatever wakes the app (Android: WorkManager, iOS: a background
/// refresh): per provider the same check the app makes (<see cref="WatchedLines.CheckAsync"/>, through the provider scope
/// the widgets use, on the check's own gate). Nothing is fetched for an empty watch set.
/// </summary>
public static class WatchedLinesCheck
{
	/// <summary>
	/// The words of the notification for what changed, or null for nothing new (the first sight of a line is its baseline,
	/// not news). A failure propagates when there is no news to tell: the platform decides about another try.
	/// </summary>
	public static async Task<string?> RunAsync(CancellationToken cancellationToken = default)
	{
		// The check runs in the app's process; the services have existed since the process start (the widget path).
		IServiceProvider services =
			IPlatformApplication.Current?.Services
				?? throw new InvalidOperationException("The app services are not available.");

		NetworkService? network = services.GetService<NetworkService>();
		ProviderRegistry? providers = services.GetService<ProviderRegistry>();

		if (network is null || providers is null)
		{
			throw new InvalidOperationException("The network service is not available.");
		}

		List<string> changedLines = [];
		Exception? failure = null;

		foreach (string providerId in WatchedLines.Load().Select(line => line.ProviderId)
			.Distinct(StringComparer.OrdinalIgnoreCase))
		{
			if (providers.Find(providerId) is null)
			{
				// Lines of a provider the app no longer knows cannot be checked; the states of other providers stay.
				DiagnosticLog.Write($"Watched lines of an unknown provider are not checked: {providerId}");

				continue;
			}

			// The provider scope of the widgets: the fetch answers through the provider the lines belong to,
			// whichever one the app shows right now.
			using (providers.Override(providerId))
			{
				try
				{
					WatchedLineCheckResult result =
						await WatchedLines.CheckAsync(network, providerId, tells: true, cancellationToken).ConfigureAwait(false);

					changedLines.AddRange(
						result.Changed.Where(change => change.Kind == LineDisruptionChangeKind.Changed)
							.Select(change => change.LineName));
				}
				catch (Exception ex)
				{
					// What another provider's check found is marked as told: it must still be told.
					DiagnosticLog.Write($"Watched lines of {providerId} not checked: {ex.Message}");
					failure = ex;
				}
			}

			if (cancellationToken.IsCancellationRequested) break;
		}

		if (changedLines.Count == 0)
		{
			if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(failure);

			return null;
		}

		WatchedLineStrings strings = LocalizationService.Current.CurrentStrings.WatchedLines;

		return changedLines.Count == 1
			? string.Format(CultureInfo.CurrentCulture, strings.NotifChangedSingle, changedLines[0])
			: string.Format(CultureInfo.CurrentCulture, strings.NotifChangedMany, changedLines.Count, string.Join(", ", changedLines));
	}
}
