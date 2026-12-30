using DDjourneys.Core.Diagnostics;
using DDjourneys.Contract;
using DDjourneys.Controls;
using DDjourneys.Core.Models;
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
		if (IsLocating) return null;

		IsLocating = true;

		try
		{
			(double Latitude, double Longitude)? position = await _locator.LocateAsync(rough: quiet);

			// A rough position names no stop.
			if (position is not { } here || _locator.IsCoarse)
			{
				DiagnosticLog.Write($"[Plan] no position: {_locator.Failure}");

				if (!quiet) await TellAsync(_locator.FailureText);

				return null;
			}

			TimeSpan timeout = TimeSpan.FromSeconds(_settings.TimeoutSeconds);

			// "Start at my exact position": the address at the position, not the nearest stop.
			if (_settings.ExactPosition && await _locations.ResolveAddressAsync(here.Latitude, here.Longitude,
					timeout: timeout) is { } address)
			{
				return address;
			}

			IReadOnlyList<Location> stops =
				await _locations.SearchByCoordinatesAsync(here.Latitude, here.Longitude, timeout: timeout);

			if (stops.Count == 0)
			{
				if (!quiet)
				{
					await TellAsync(_localization.CurrentStrings.Plan.NoStopNearby);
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

	private async Task UseLocationAsync(bool isFrom)
	{
		if (await FindStopNearMeAsync() is not { } stop) return;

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
		_store.SetHome(place);
	}

	/// <summary>
	/// The input mode (a setting): the start search opens AT ONCE, every time - nothing is assumed (the device position
	/// is one row of that search, home, favourites and recents the others); the destination search follows the choice.
	/// </summary>
	public async Task StartInputModeAsync()
	{
		try
		{
			if (OpenPlaceSearch is null) return;

			_inputStep = InputStep.Start;
			await OpenPlaceSearch(true);
		}
		catch (Exception ex)
		{
			_inputStep = InputStep.None;
			DiagnosticLog.Write($"Input mode failed: {ex}");
		}
	}

	/// <summary>
	/// The input mode after an answer of its search: takes the answer and says which end the open search asks for next
	/// (true: the start). Null: nothing is left to ask, or the answer is not one of the input mode. For "my location"
	/// (no <paramref name="place"/>) the position fills the start behind the destination search (no wait, no dialog).
	/// </summary>
	public bool? NextEnd(Location? place, bool isFrom)
	{
		switch (_inputStep)
		{
			case InputStep.Start when isFrom && To is null:
				From = place;
				_inputStep = place is null ? InputStep.Destination : InputStep.None;
				_inputLocate = place is null ? FillStartFromPositionAsync() : null;

				return false;

			// The position has found nothing: the start is asked for after all.
			case InputStep.Destination when !isFrom && place is not null && From is null && _inputLocate is { IsCompleted: true }:
				To = place;
				_inputStep = InputStep.None;
				_inputLocate = null;

				return true;

			default:
				return null;
		}
	}

	/// <summary>"My location" chosen in a start search outside the input mode: the planner locates like its own locate button.</summary>
	public async Task StartFromPositionAsync()
	{
		_inputStep = InputStep.None;

		try
		{
			await UseLocationAsync(true);
		}
		catch (Exception ex) { DiagnosticLog.Write($"Start from the position failed: {ex}"); }
	}

	/// <summary>The input mode's destination is in: while the position is still looked for, the planner waits for the start.</summary>
	public async Task ContinueInputModeAsync(bool pickedFrom)
	{
		InputStep step = _inputStep;
		_inputStep = InputStep.None;

		try
		{
			if (step != InputStep.Destination || pickedFrom || OpenPlaceSearch is not { } open) return;

			if (_inputLocate is { } locate) await locate;

			if (From is null) await open(true);
		}
		catch (Exception ex) { DiagnosticLog.Write($"Input mode, next step failed: {ex}"); }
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
			if (await FindStopNearMeAsync(quiet: true) is { } here && From is null)
			{
				From = here;
			}
		}
		catch (Exception ex) { DiagnosticLog.Write($"Input mode: no start from the position: {ex.Message}"); }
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
				await TellAsync(_localization.CurrentStrings.Extras.ShortcutNoHome);

				return;
			}

			if (await FindStopNearMeAsync() is not { } here) return;

			From = here;
			To = home;
			SetStopovers([]);
			IsArrival = false;

			SetNow();

			if (CanSearch)
			{
				await SearchAsync();
			}
		}
		catch (Exception ex) { DiagnosticLog.Write($"Take me home failed: {ex}"); }
	}

	private void GoHome()
	{
		if (_store.Home is { } home)
		{
			To = home;
		}
	}
}
