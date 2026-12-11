using DDjourneys.Core.Diagnostics;
using System.Collections.ObjectModel;
using System.Globalization;
using DDjourneys.Controls;
using DDjourneys.Core.Models;
using DDjourneys.Core.Providers;
using DDjourneys.Core.Providers.Abstractions;
using DDjourneys.Core.Services;
using DDjourneys.Localization;
using DDjourneys.Support;
using Location = DDjourneys.Core.Models.Location;

namespace DDjourneys.Pages;

public sealed partial class DeparturesViewModel
{
	private async Task ToggleAccessibilityAsync()
	{
		ShowAccessibility = !ShowAccessibility;

		if (ShowAccessibility
			&& Stop is { } stop
			&& !ReferenceEquals(_accessibilityFor, stop))
		{
			await LoadAccessibilityAsync(stop);
		}
	}

	private async Task LoadAccessibilityAsync(Location stop)
	{
		AccessibilityMessage = _localization.CurrentStrings.Common.Loading;

		try
		{
			IReadOnlyList<StopAccessibility> entries =
				await _openData.GetStopAccessibilityAsync(
					stop,
					timeout: TimeSpan.FromSeconds(_settings.TimeoutSeconds));

			if (!ReferenceEquals(Stop, stop) || IsDisposed)
			{
				return;
			}

			_accessibilityFor = stop;
			Accessibility.Clear();

			foreach (StopAccessibility entry in entries)
			{
				Accessibility.Add(new AccessRow(entry));
			}

			AccessibilityMessage =
				entries.Count == 0
					? _localization.CurrentStrings.Extras.AccessNone
					: string.Empty;
		}
		catch (Exception ex)
		{
			DiagnosticLog.Write($"Accessibility failed: {ex.Message}");

			// A late failure for a stop that is no longer shown says nothing about the one that is.
			if (IsDisposed || !ReferenceEquals(Stop, stop))
			{
				return;
			}

			AccessibilityMessage = _localization.CurrentStrings.Common.SomethingWentWrong;
		}
	}

	private async Task ToggleServicePointsAsync()
	{
		ShowServicePoints = !ShowServicePoints;

		if (ShowServicePoints
			&& !_servicePointsLoaded)
		{
			await LoadServicePointsAsync();
		}
	}

	private async Task LoadServicePointsAsync()
	{
		(double Latitude, double Longitude)? around =
			Stop is { Latitude: { } latitude, Longitude: { } longitude }
				? (latitude, longitude)
				: _here;

		if (around is not { } center)
		{
			ServicePointsMessage = _localization.CurrentStrings.Extras.ServiceNeedsPosition;

			return;
		}

		ServicePointsMessage = _localization.CurrentStrings.Common.Loading;

		Location? forStop = Stop;

		try
		{
			IReadOnlyList<ServicePoint> points =
				await _openData.GetServicePointsAsync(
					center.Latitude,
					center.Longitude,
					timeout: TimeSpan.FromSeconds(_settings.TimeoutSeconds));

			if (IsDisposed
				|| !ReferenceEquals(Stop, forStop))
			{
				return;
			}

			ServicePoints.Clear();

			foreach (ServicePoint point in points)
			{
				ServicePoints.Add(new ServicePointRow(point) { Owner = this });
			}

			_servicePointsLoaded = true;

			ServicePointsMessage =
				points.Count == 0
					? _localization.CurrentStrings.Extras.ServiceNone
					: string.Empty;

			OnPropertyChanged(nameof(ServicePointsSummary));
		}
		catch (Exception ex)
		{
			DiagnosticLog.Write($"Service points failed: {ex.Message}");

			if (IsDisposed || !ReferenceEquals(Stop, forStop))
			{
				return;
			}

			ServicePointsMessage = _localization.CurrentStrings.Common.SomethingWentWrong;
		}
	}

	private async Task OpenServicePointAsync(ServicePointRow row)
	{
		try
		{
			await MapScenes.OpenAsync(
				MapScenes.FromStops(null, (Location[])[], (ServicePoint[])[row.Point]),
				row.Name);
		}
		catch (Exception ex)
		{
			DiagnosticLog.Write($"Opening the map failed: {ex.Message}");
		}
	}

	private async Task OpenMapAsync()
	{
		try
		{
			ExtrasStrings strings = _localization.CurrentStrings.Extras;

			bool shown =
				await MapScenes.OpenAsync(
					MapScenes.FromStops(
						Stop,
						Nearby.Select(row => row.Stop),
						ShowServicePoints
							? ServicePoints.Select(row => row.Point)
							: []),
					Stop?.Name ?? strings.MapStopTitle);

			if (!shown)
			{
				Message = strings.MapNoData;
			}
		}
		catch (Exception ex)
		{
			DiagnosticLog.Write($"Opening the map failed: {ex.Message}");
		}
	}

	private async Task ToggleLinesAsync()
	{
		ShowLines = !ShowLines;

		if (ShowLines
			&& !_linesLoaded
			&& Stop is { } stop)
		{
			await LoadLinesAsync(stop);
		}
	}

	private async Task LoadStopInfoAsync(Location stop)
	{
		_info?.Cancel();

		var cts = new CancellationTokenSource();
		_info = cts;

		try
		{
			// The stop's lines are the filter chip row's full set, so they load with the stop (cached ten
			// minutes); the lines section then only shows them.
			_ = LoadLinesAsync(stop);

			if (stop.Latitude is { } latitude
				&& stop.Longitude is { } longitude)
			{
				TariffZone? zone =
					await _network.FindTariffZoneAsync(latitude, longitude, cts.Token);

				if (!cts.IsCancellationRequested
					&& ReferenceEquals(Stop, stop))
				{
					ZoneText =
						zone is null
							? null
							: string.Format(
								CultureInfo.CurrentCulture,
								_localization.CurrentStrings.Departures.TariffZone,
								zone);
				}
			}
		}
		catch (OperationCanceledException)
		{
		}
		catch (Exception ex)
		{
			// The zone is a nicety: the departures do not depend on it.
			DiagnosticLog.Write($"Tariff zone failed: {ex.Message}");
		}
	}

	private async Task LoadLinesAsync(Location stop)
	{
		try
		{
			IReadOnlyList<StopLine> lines =
				await _network.GetStopLinesAsync(stop);

			if (!ReferenceEquals(Stop, stop) || IsDisposed)
			{
				return;
			}

			Lines.Clear();

			foreach (StopLine line in lines.OrderBy(line => line.Name, StringComparer.CurrentCultureIgnoreCase))
			{
				// The star state comes with the row (the watch list is read once per load).
				Lines.Add(
					new StopLineRow(line)
					{
						Owner = this,
						IsWatched = WatchedLines.IsWatched(stop.ProviderId, line.Name)
					});
			}

			_linesLoaded = true;
			OnPropertyChanged(nameof(HasLines));
			OnPropertyChanged(nameof(LinesSummary));
			RebuildLineChips();
		}
		catch (OperationCanceledException)
		{
		}
		catch (Exception ex)
		{
			DiagnosticLog.Write($"Stop lines failed: {ex.Message}");
		}
	}
}
