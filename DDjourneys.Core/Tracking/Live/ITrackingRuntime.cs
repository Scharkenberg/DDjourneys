namespace DDjourneys.Core.Tracking.Live;

/// <summary>
/// Keeps the tracker's polling running while a journey is under way. On Android this is a
/// foreground service (the process would otherwise be frozen with the screen off); platforms
/// without such a mechanism poll while the app runs (<see cref="InProcessTrackingRuntime"/>).
/// </summary>
public interface ITrackingRuntime
{
	/// <summary>Asks the platform to keep the app alive; false if it refused (try again later).</summary>
	bool TryKeepAlive();

	/// <summary>Monitoring is no longer needed.</summary>
	void Release();

	/// <summary>The app was suspended although it asked to be kept alive.</summary>
	void StoodStill() { }

	/// <summary>False while the user's settings do not let the app go on out of sight.</summary>
	bool RunsHidden => true;

	/// <summary>The device's power saving mode is on: the service is asked less often.</summary>
	bool SavesPower => false;

	/// <summary>The system can start or wake the app at a set time: nothing has to run while journeys only wait.</summary>
	bool CanWake => false;

	/// <summary>When the tracker next has something to do, on the device's clock (null: nothing). Replaces the time before.</summary>
	void WakeAt(DateTimeOffset? at) { }
}

/// <summary>Polling lives as long as the app; nothing to start or stop.</summary>
public sealed class InProcessTrackingRuntime : ITrackingRuntime
{
	public bool TryKeepAlive() => true;

	public void Release() { }
}

/// <summary>Whether the user lets the app post the notifications that carry live updates.</summary>
public interface INotificationAccess
{
	/// <summary>False only when notifications are blocked; true where nothing can block them.</summary>
	Task<bool> CanNotifyAsync(CancellationToken cancellationToken = default);

	/// <summary>Asks for permission where the platform requires it. Never throws.</summary>
	Task RequestAsync();
}

/// <summary>Platforms without a notification permission.</summary>
public sealed class UnrestrictedNotificationAccess : INotificationAccess
{
	public Task<bool> CanNotifyAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);

	public Task RequestAsync() => Task.CompletedTask;
}
