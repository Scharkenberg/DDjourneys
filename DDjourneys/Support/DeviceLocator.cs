using DDjourneys.Core.Diagnostics;
using DDjourneys.Localization;

namespace DDjourneys.Support;

/// <summary>Why a device position could not be had.</summary>
public enum DeviceLocationFailure
{
	None,
	PermissionDenied,

	/// <summary>Only a rough position is allowed or known: kilometres wide, too wide to name the nearest stop.</summary>
	Coarse,
	Unavailable
}

/// <summary>
/// The device's current position: asks for the location permission when needed, then takes the system's
/// last fix when it is young and precise, else a fresh one (a cached fix can be hours old, which would put
/// the passenger at the wrong stop).
/// </summary>
public sealed class DeviceLocator
{
	private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

	/// <summary>A system fix at most this old is taken instead of asking for a new one (a walk of about 100 m).</summary>
	private static readonly TimeSpan FreshEnough = TimeSpan.FromSeconds(90);

	/// <summary>A system fix must be at least this precise to be taken (Medium asks for 100-500 m on Android).</summary>
	private const double PreciseEnoughMeters = 150;

	/// <summary>A wider fix says which part of the city it is, not which stop is near.</summary>
	private const double CoarseMeters = 1000;

	/// <param name="rough">
	/// A rough position will do (the map's centre), and the person is not asked for more; <see cref="IsCoarse"/> says so.
	/// </param>
	/// <returns>The position, or null with the reason in <see cref="Failure"/>.</returns>
	public async Task<(double Latitude, double Longitude)?> LocateAsync(
		CancellationToken cancellationToken = default, bool rough = false)
	{
		try
		{
			// Permission APIs and sensors expect the main thread.
			return await MainThread.InvokeOnMainThreadAsync(
				() => LocateCoreAsync(rough, cancellationToken)).ConfigureAwait(false);
		}
		catch (Exception ex) when (ex is FeatureNotSupportedException
			or FeatureNotEnabledException
			or PermissionException
			or OperationCanceledException)
		{
			DiagnosticLog.Write($"Device location failed: {ex.Message}");

			Failure = ex is PermissionException
				? DeviceLocationFailure.PermissionDenied
				: DeviceLocationFailure.Unavailable;

			return null;
		}
	}

	/// <summary>Reason the last <see cref="LocateAsync"/> returned null.</summary>
	public DeviceLocationFailure Failure { get; private set; }

	/// <summary>The last position is a rough one.</summary>
	public bool IsCoarse { get; private set; }

	/// <summary>What to tell the person about <see cref="Failure"/>.</summary>
	public string FailureText
	{
		get
		{
			PlanStrings strings = LocalizationService.Current.CurrentStrings.Plan;

			return
				Failure switch
				{
					DeviceLocationFailure.PermissionDenied => strings.LocationPermissionDenied,
					DeviceLocationFailure.Coarse => strings.LocationCoarse,
					_ => strings.LocationUnavailable
				};
		}
	}

	private async Task<(double Latitude, double Longitude)?> LocateCoreAsync(bool rough, CancellationToken cancellationToken)
	{
		Failure = DeviceLocationFailure.None;
		IsCoarse = false;

		PermissionStatus status = await Permissions.CheckStatusAsync<Permissions.LocationWhenInUse>();

		if (status != PermissionStatus.Granted)
		{
			status = await Permissions.RequestAsync<Permissions.LocationWhenInUse>();
		}

		// Restricted: Android's word for "approximate location only".
		if (status is not (PermissionStatus.Granted or PermissionStatus.Restricted))
		{
			Failure = DeviceLocationFailure.PermissionDenied;

			return null;
		}

#if IOS
		if (!rough)
		{
			using var manager = new CoreLocation.CLLocationManager();

			// "Precise Location" is off for the app: iOS asks whether it may have it this once.
			if (manager.AccuracyAuthorization == CoreLocation.CLAccuracyAuthorization.ReducedAccuracy)
			{
				try { await manager.RequestTemporaryFullAccuracyAuthorizationAsync("NearestStop"); }
				catch (Foundation.NSErrorException ex) { DiagnosticLog.Write($"[Location] exact position not given: {ex.Message}"); }
			}
		}
#endif

		// A fix the system took moments ago (any app, the map, the last locate) is as good as a new one and comes
		// at once; a new one can take seconds. Only a young and precise one counts (an old fix would put the
		// passenger at the wrong stop).
		Microsoft.Maui.Devices.Sensors.Location? fix = await Geolocation.Default.GetLastKnownLocationAsync();

		if (fix is not null
			&& DateTimeOffset.UtcNow - fix.Timestamp <= FreshEnough
			&& fix.Accuracy is { } accuracy
			&& accuracy <= PreciseEnoughMeters)
		{
			DiagnosticLog.Write($"[Location] recent fix used ({(DateTimeOffset.UtcNow - fix.Timestamp).TotalSeconds:F0} s, {accuracy:F0} m)");
		}
		else
		{
			fix = await Geolocation.Default.GetLocationAsync(
				new GeolocationRequest(GeolocationAccuracy.Medium, Timeout), cancellationToken);
		}

		if (fix is null)
		{
			Failure = DeviceLocationFailure.Unavailable;

			return null;
		}

		IsCoarse = fix.Accuracy > CoarseMeters;

		if (IsCoarse)
		{
			DiagnosticLog.Write($"[Location] only a rough fix ({fix.Accuracy:F0} m)");

			if (rough) return (fix.Latitude, fix.Longitude);

			Failure = DeviceLocationFailure.Coarse;

			return null;
		}

		Remember(fix.Latitude, fix.Longitude);

		return (fix.Latitude, fix.Longitude);
	}

	private const string LastFixKey = "device.lastFix";

	/// <summary>Keeps the fix so a widget, which cannot ask for one in the background, has a position to work with.</summary>
	private static void Remember(double latitude, double longitude)
	{
		try
		{
			Preferences.Default.Set(
				LastFixKey,
				string.Create(System.Globalization.CultureInfo.InvariantCulture,
					$"{latitude:R};{longitude:R};{DateTimeOffset.UtcNow.ToUnixTimeSeconds()}"));
		}
		catch (Exception ex) { DiagnosticLog.Write($"Remembering the position failed: {ex.Message}"); }
	}

	/// <summary>The last position this app took itself, with the time it was taken; null when there is none.</summary>
	public static (double Latitude, double Longitude, DateTimeOffset At)? LastFix()
	{
		try
		{
			string[] parts = Preferences.Default.Get(LastFixKey, string.Empty).Split(';');

			if (parts.Length == 3
				&& double.TryParse(parts[0], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double latitude)
				&& double.TryParse(parts[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double longitude)
				&& long.TryParse(parts[2], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out long seconds))
			{
				return (latitude, longitude, DateTimeOffset.FromUnixTimeSeconds(seconds));
			}
		}
		catch (Exception ex) { DiagnosticLog.Write($"Reading the last position failed: {ex.Message}"); }

		return null;
	}
}
