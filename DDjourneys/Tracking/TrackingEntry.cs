using DDjourneys.Core.Diagnostics;
using DDjourneys.Core.Tracking;
using DDjourneys.Core.Tracking.Live;
using DDjourneys.Support;

namespace DDjourneys.Tracking;

/// <summary>The way to the tracker for what the system starts: alarms, notification buttons, the app coming to the front.</summary>
internal static class TrackingEntry
{
	/// <summary>The bridge with the tracker on it: in a fresh process it is created here, which takes a while (never on the UI thread).</summary>
	public static TrackingCallbackBridge Bridge(IServiceProvider? services = null)
	{
		services ??= IPlatformApplication.Current!.Services;
		_ = services.GetRequiredService<IJourneyTracker>();

		return services.GetRequiredService<TrackingCallbackBridge>();
	}

	/// <summary>
	/// The app came to the front: reloads the followed journeys and starts monitoring again (the system may have stopped it
	/// meanwhile). After the first frame; after starts that did not finish the first screen comes first.
	/// </summary>
	public static async Task ResumeAsync()
	{
		try
		{
			await Task.Delay(StartupGuard.IsSafeStart ? TimeSpan.FromSeconds(20) : TimeSpan.FromMilliseconds(400)).ConfigureAwait(false);
			await Bridge().ResumeAsync().ConfigureAwait(false);
		}
		catch (Exception ex) { DiagnosticLog.Write($"Journey tracking resume failed: {ex.Message}"); }
	}
}
