using DDjourneys.Core.Diagnostics;
using System.Collections.ObjectModel;
using System.Globalization;
using DDjourneys.Contract;
using DDjourneys.Controls;
using DDjourneys.Core.Models;
using DDjourneys.Core.Providers;
using DDjourneys.Core.Providers.Abstractions;
using DDjourneys.Core.Services;
using DDjourneys.Core.Tracking;
using DDjourneys.Localization;
using DDjourneys.Support;
using Location = DDjourneys.Core.Models.Location;

namespace DDjourneys.Pages;

public sealed partial class PlanViewModel
{
	/// <summary>
	/// The stop nearest to the device, or null (the passenger has been told why, unless <paramref name="quiet"/>).
	/// Routing works between stops only, so a position is always turned into one.
	/// </summary>
	private async Task<Location?> FindStopNearMeAsync(bool quiet = false)
	{
		if (IsLocating)
		{
			return null;
		}

		IsLocating = true;

		try
		{
			(double Latitude, double Longitude)? position =
				await _locator.LocateAsync();

			if (position is not { } here)
			{
				DiagnosticLog.Write($"[Plan] no position: {_locator.Failure}");

				if (!quiet)
				{
					await TellAsync(
					_locator.Failure == DeviceLocationFailure.PermissionDenied
						? _localization.CurrentStrings.Plan.LocationPermissionDenied
						: _localization.CurrentStrings.Plan.LocationUnavailable);
				}

				return null;
			}

			TimeSpan timeout =
				TimeSpan.FromSeconds(_settings.TimeoutSeconds);

			// "Start at my exact position": the address at the position, not the nearest stop.
			if (_settings.ExactPosition
				&& await _locations.ResolveAddressAsync(
					here.Latitude,
					here.Longitude,
					timeout: timeout) is { } address)
			{
				return address;
			}

			IReadOnlyList<Location> stops =
				await _locations.SearchByCoordinatesAsync(
					here.Latitude,
					here.Longitude,
					timeout: timeout);

			if (stops.Count == 0)
			{
				if (!quiet)
				{
					await TellAsync(
						_localization.CurrentStrings.Plan.NoStopNearby);
				}

				return null;
			}

			return stops[0];
		}
		finally
		{
			IsLocating = false;
		}
	}


	private async Task UseLocationAsync(
		bool isFrom)
	{
		if (await FindStopNearMeAsync() is not { } stop)
		{
			return;
		}

		if (isFrom)
		{
			From = stop;
		}
		else
		{
			To = stop;
		}
	}


	/// <summary>Home is chosen like any place: searched for, or picked from the favourites, recents or the device position.</summary>
	private async Task SetHomeAsync()
	{
		if (OpenHomeSearch is not null)
		{
			await OpenHomeSearch();
		}
	}

	/// <summary>The answer of the place search for home.</summary>
	public void SetHome(Location place)
	{
		ArgumentNullException.ThrowIfNull(place);

		_store.SetHome(place);
	}


	/// <summary>
	/// The input mode (a setting): the search for the destination opens AT ONCE, ready for typing, and the start
	/// is filled in behind it - the place chosen in the settings immediately, the device position whenever it
	/// arrives (the planner's start row shows that it is locating). Nothing waits for the position, and a position
	/// that cannot be had (no permission, no fix, no stop) leaves the start empty without a dialog: the passenger
	/// is typing, not looking at the planner. A start the passenger set meanwhile is never overwritten.
	/// </summary>
	public async Task StartInputModeAsync()
	{
		try
		{
			if (OpenPlaceSearch is null)
			{
				return;
			}

			if (_settings.StartFrom == StartFromKind.Place && _settings.StartFromPlace is { } chosen)
			{
				From = chosen;
				await OpenPlaceSearch(false);

				return;
			}

			// The position can only fill the start when the app may ask for it without a prompt; otherwise the start
			// is asked for FIRST (the passenger would otherwise type the start into the destination search), and
			// the destination search follows the choice.
			if (await Permissions.CheckStatusAsync<Permissions.LocationWhenInUse>() == PermissionStatus.Granted)
			{
				_inputLocate = FillStartFromPositionAsync();
				_inputStep = InputStep.Destination;
				await OpenPlaceSearch(false);
			}
			else
			{
				_inputStep = InputStep.Start;
				await OpenPlaceSearch(true);
			}
		}
		catch (Exception ex)
		{
			_inputStep = InputStep.None;
			DiagnosticLog.Write($"Input mode failed: {ex}");
		}
	}

	/// <summary>The input mode's next step after a place came back from the search (called by the planner page).</summary>
	public async Task ContinueInputModeAsync(bool pickedFrom)
	{
		InputStep step = _inputStep;
		_inputStep = InputStep.None;

		try
		{
			if (OpenPlaceSearch is null)
			{
				return;
			}

			if (step == InputStep.Start && pickedFrom && To is null)
			{
				await OpenPlaceSearch(false);
			}
			else if (step == InputStep.Destination && !pickedFrom)
			{
				// The start comes from the position; when that found nothing, the start is asked for now.
				if (_inputLocate is { } locate)
				{
					await locate;
				}

				if (From is null)
				{
					await OpenPlaceSearch(true);
				}
			}
		}
		catch (Exception ex)
		{
			DiagnosticLog.Write($"Input mode, next step failed: {ex}");
		}
		finally
		{
			_inputLocate = null;
		}
	}

	private enum InputStep
	{
		None,
		Start,
		Destination
	}

	private InputStep _inputStep;
	private Task? _inputLocate;

	private async Task FillStartFromPositionAsync()
	{
		try
		{
			if (await FindStopNearMeAsync(quiet: true) is { } here
				&& From is null)
			{
				From = here;
			}
		}
		catch (Exception ex)
		{
			DiagnosticLog.Write($"Input mode: no start from the position: {ex.Message}");
		}
	}


	/// <summary>
	/// The quick action "take me home": from the stop nearest to the device to the home stop, now, and search.
	/// Without a home the passenger is told to set one.
	/// </summary>
	public async Task TakeMeHomeAsync()
	{
		try
		{
			if (_store.Home is not { } home)
			{
				await TellAsync(
					_localization.CurrentStrings.Extras.ShortcutNoHome);

				return;
			}

			if (await FindStopNearMeAsync() is not { } here)
			{
				return;
			}

			From = here;
			To = home;
			Via = null;
			IsArrival = false;

			SetNow();

			if (CanSearch)
			{
				await SearchAsync();
			}
		}
		catch (Exception ex)
		{
			DiagnosticLog.Write($"Take me home failed: {ex}");
		}
	}


	private void GoHome()
	{
		if (_store.Home is { } home)
		{
			To = home;
		}
	}


	private async Task UseSavedRouteAsync(
		SavedRoute? route)
	{
		if (route is null)
		{
			return;
		}

		From = route.From;
		To = route.To;
		Via = null;

		if (CanSearch)
		{
			await SearchAsync();
		}
	}
}
