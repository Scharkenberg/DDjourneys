using DDjourneys.Core.Diagnostics;
using System.Globalization;
using DDjourneys.Controls;
using DDjourneys.Core.Models;
using DDjourneys.Core.Providers.Abstractions;
using DDjourneys.Core.Services;
using DDjourneys.Support;

namespace DDjourneys.Pages;

public sealed partial class DeparturesViewModel
{
	// ---------- The line filter and the cancelled toggle ----------

	private void ToggleLine(LineFilterChip chip)
	{
		if (!_selectedLines.Remove(chip.Key))
		{
			_selectedLines.Add(chip.Key);
		}

		ApplyLineFilter();
		LoadMoreForFilter();
	}

	/// <summary>Long press on a chip: exactly this line; a long press on the only picked line clears the filter.</summary>
	private void OnlyLine(LineFilterChip chip)
	{
		if (_selectedLines.Count == 1 && _selectedLines.Contains(chip.Key))
		{
			_selectedLines.Clear();
		}
		else
		{
			_selectedLines.Clear();
			_selectedLines.Add(chip.Key);
		}

		ApplyLineFilter();
		LoadMoreForFilter();
	}

	private void ClearLineFilter()
	{
		_selectedLines.Clear();

		ApplyLineFilter();
	}

	/// <summary>The picked lines have few rows on the board that is there: a longer one comes quietly.</summary>
	private void LoadMoreForFilter()
	{
		if (_selectedLines.Count == 0 || _currentLimit >= FilteredLimit || _current.Count < _currentLimit || Rows.Count >= 10) return;

		_refreshAt = Environment.TickCount64 - 60_000;
		_ = RefreshAsync(silent: true);
	}

	/// <summary>The message on screen is about a board emptied by the filter.</summary>
	private bool _saidEmpty;

	/// <summary>Departures there are, but none is shown: says whether the picked lines have none or they are all cancelled.</summary>
	private void SayWhyEmpty()
	{
		if (Rows.Count == 0 && _current.Count > 0)
		{
			Message = BoardFilter.Apply(_current, _selectedLines, showCancelled: true).Count > 0
				? _localization.CurrentStrings.Departures.AllCancelled
				: _localization.CurrentStrings.Departures.NoneOfLines;
			_saidEmpty = true;
		}
		else if (_saidEmpty)
		{
			_saidEmpty = false;
			Message = string.Empty;
		}
	}

	/// <summary>Carries a changed pick to the chips and the board.</summary>
	private void ApplyLineFilter()
	{
		foreach (LineFilterChip chip in LineChips)
		{
			chip.IsSelected = _selectedLines.Contains(chip.Key);
		}

		OnPropertyChanged(nameof(HasLineSelection));
		RebuildRows();
	}

	/// <summary>
	/// The chip row: every line the stop's lines say or the fetched board shows, one chip each (multi-select,
	/// see the commands). A chip that is there stays: the row scrolls, and a rebuild would jump it back.
	/// </summary>
	private void RebuildLineChips()
	{
		IEnumerable<(string Name, TransitMode Mode)> lines =
			Lines.Select(row => (row.Line.Name, row.Line.Mode))
				.Concat(_current.Select(departure => (departure.Line.Name, departure.Line.Mode)));

		HashSet<string> seen = [with(StringComparer.Ordinal)];
		List<LineFilterChip> chips = [];

		foreach ((string name, TransitMode mode) in lines.OrderBy(line => line.Name, LineOrder.Instance))
		{
			if (seen.Add(BoardFilter.LineKey(name)))
			{
				string key = BoardFilter.LineKey(name);
				chips.Add(new LineFilterChip(name, key, ToggleLine, OnlyLine) { IsSelected = _selectedLines.Contains(key) });
			}
		}

		CollectionSync.Merge(LineChips, chips, static (shown, next) => shown.Key == next.Key);

		// A line without a chip (changed stop, switched provider) must not go on filtering silently.
		_selectedLines.IntersectWith((List<string>)[.. chips.Select(chip => chip.Key)]);

		Notify(nameof(ShowLineFilter), nameof(HasLineSelection));
		ApplyLineFilter();
	}

	// ---------- Nearby previews ----------

	/// <summary>When the previews were last asked for: a stop change right after does not ask again.</summary>
	private long _previewsAt;

	/// <summary>
	/// The next departures of the nearest nearby rows, one row at a time (the nearest first): the same shared
	/// path the "next departures around" widget uses. At most eight rows per pass, cancelled with the page.
	/// </summary>
	private async Task LoadNearbyPreviewsAsync()
	{
		_previews?.Cancel();
		_previewsAt = Environment.TickCount64;

		NearbyRow[] rows = [.. Nearby.Take(NearbyPreviewStops)];

		if (rows.Length == 0) return;

		var cts = new CancellationTokenSource();
		_previews = cts;

		try
		{
			foreach (NearbyRow row in rows)
			{
				if (cts.IsCancellationRequested || IsDisposed) return;

				IReadOnlyList<Departure> board = await NearbyBoards.NextOfAsync(_departures, row.Stop,
					arrival: false, keep: NearbyPreviewRows + NearbyBoards.Spare, lines: null,
					modes: ModeFilter.All, timeoutSeconds: _settings.TimeoutSeconds,
					cancellationToken: cts.Token);

				if (cts.IsCancellationRequested || IsDisposed) return;

				row.Adopt(
					(List<NearbyPreview>)[.. NearbyBoards.Previews(board, NearbyPreviewRows, Format.Now())
						.Select(departure => new NearbyPreview(departure))]);
			}
		}
		catch (OperationCanceledException) { }
		catch (Exception ex) { DiagnosticLog.Write($"Nearby previews failed: {ex.Message}"); }
	}
}
