using DDjourneys.Core.Diagnostics;

namespace DDjourneys.Support;

/// <summary>
/// The four tabs (see AppShell) and the one way to land on the first page of one. The same page type opened WITH
/// parameters (a board for one stop, a map with a scene) never goes through here: it opens from the page that asks,
/// like every other page (<see cref="Panes"/>).
/// </summary>
public static class TabRoots
{
	/// <summary>
	/// Lands on the first page of a tab: <see cref="Routes.Plan"/>, <see cref="Routes.Departures"/>, <see cref="Routes.Map"/>
	/// or <see cref="Routes.Settings"/>: that tab's stack and panes go. Never throws.
	/// </summary>
	public static async Task OpenAsync(string tab)
	{
		if (Shell.Current is not { } shell) return;

		try
		{
			await Panes.ToTabAsync(shell, tab);
		}
		catch (Exception ex) { DiagnosticLog.Write($"Opening '{tab}' failed: {ex.Message}"); }
	}

	/// <summary>Brings a tab to the front as it was left, like a tap on it.</summary>
	public static void Show(string tab)
	{
		if (Shell.Current?.CurrentItem is { } bar && bar.Items.FirstOrDefault(section => section.Route == tab) is { } section) bar.CurrentItem = section;
	}

	/// <summary>The tab in front goes back to its first page, panes included; nothing happens where it already shows. Never throws.</summary>
	public static async Task ToRootAsync(ShellSection tab)
	{
		if (Panes.IsRearranging || Shell.Current is not { } shell || !ReferenceEquals(shell.CurrentItem?.CurrentItem, tab)) return;

		try
		{
			(shell.CurrentPage as PanePage)?.CloseAllPanes();

			if (tab.Stack.Count > 1) await shell.GoToAsync($"//{tab.Route}");
		}
		catch (Exception ex) { DiagnosticLog.Write($"Back to the root of '{tab.Route}' failed: {ex.Message}"); }
	}
}
