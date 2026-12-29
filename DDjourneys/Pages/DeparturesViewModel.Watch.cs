using DDjourneys.Support;

namespace DDjourneys.Pages;

public sealed partial class DeparturesViewModel
{
	/// <summary>Created on first use: a partial file cannot set a get-only property from the main file's constructor.</summary>
	public Command<StopLineRow> ToggleWatchCommand => field ??= new Command<StopLineRow>(ToggleWatchLine);

	private void ToggleWatchLine(StopLineRow? row)
	{
		if (row is null || Stop is not { } stop || string.IsNullOrWhiteSpace(stop.ProviderId)) return;

		row.IsWatched = WatchedLines.Toggle(stop.ProviderId, row.Line.Name);
	}
}
