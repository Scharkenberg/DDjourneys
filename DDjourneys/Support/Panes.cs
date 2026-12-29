using DDjourneys.Core.Diagnostics;

namespace DDjourneys.Support;

/// <summary>
/// Navigation between pages, with one rule: where the window has room for two or more panes, every page opens beside
/// the page that asked for it (see <see cref="PanePage"/>); in a narrow window it is an ordinary Shell push. Also turns
/// the Shell stack into panes and back when the window width crosses the limit.
/// </summary>
public static class Panes
{
	/// <summary>True while pages move between the Shell stack and panes; the page transition stays out of it.</summary>
	public static bool IsRearranging { get; private set; }

	/// <summary>The current page shows panes: Back closes the deepest one (instead of leaving the page).</summary>
	public static bool CanGoBack => Shell.Current?.CurrentPage is PanePage { PaneCount: > 0 };

	/// <summary><see cref="CanGoBack"/> may have changed (panes opened or closed, another page came to the front).</summary>
	public static event EventHandler? BackChanged;

	/// <summary>Closes the deepest pane of the current page; false when there is none (Back then does what it always does).</summary>
	public static bool GoBack() => Shell.Current?.CurrentPage is PanePage page && page.ClosePane();

	internal static void NotifyBackChanged() => BackChanged?.Invoke(null, EventArgs.Empty);

	/// <summary>
	/// Opens <paramref name="route"/>. <paramref name="from"/> is the page or view model asking: the new page stands right of
	/// it, in place of what stood there. Without it (a link, a notification) it stands after everything that is open.
	/// </summary>
	public static async Task GoToAsync(string route, ShellNavigationQueryParameters parameters, object? from = null)
	{
		Perf.Mark($"go to {route}");

		if (Shell.Current is not { } shell) return;

		if (IsRearranging || shell.CurrentPage is not PanePage { IsWide: true } host)
		{
			await shell.GoToAsync(route, parameters);

			return;
		}

		// Nobody's page (the planner's bell) that is already open: it comes into view, nothing is opened twice.
		for (int i = host.PaneCount; from is null && parameters.Count == 0 && i > 0; i--)
		{
			if (Routing.GetRoute(host.PageAt(i)) != route) continue;

			if (host.PaneCount - i >= host.Capacity) host.CloseFrom(i + 1);

			return;
		}

		int index = host.IndexOf(from) is >= 0 and int asking ? asking : host.PaneCount;

		// What the tap asks for already stands there.
		if (parameters.Count == 0 && index < host.PaneCount && Routing.GetRoute(host.PageAt(index + 1)) == route) return;

		if (Routing.GetOrCreateContent(route, IPlatformApplication.Current?.Services) is not PanePage page) return;

		Deliver(page, parameters);
		host.Open(page, index);
	}

	/// <summary>
	/// The page <paramref name="from"/> is done (a place search, a pick map): it closes, with everything opened from it, and
	/// its answer goes to the page it was opened from.
	/// </summary>
	public static async Task ReturnAsync(object from, ShellNavigationQueryParameters? answer = null)
	{
		if (Shell.Current is not { } shell) return;

		if (shell.CurrentPage is PanePage host)
		{
			int index = host.IndexOf(from);

			// The page has gone meanwhile (back, while it still asked something): what stands there now is not its to close.
			if (index < 0) return;

			if (index == 0)
			{
				await (answer is null ? shell.GoToAsync("..") : shell.GoToAsync("..", answer));

				return;
			}

			host.CloseFrom(index);
			if (answer is not null) Deliver(host.PageAt(index - 1), answer);
		}
	}

	/// <summary>Back to the start page: every page on every stack drops its panes first (each tab keeps its own).</summary>
	public static Task ToStartAsync(Shell shell) => ToTabAsync(shell, Routes.Plan);

	/// <summary>
	/// To the first page of a tab: its panes go, the absolute route unwinds its stack. The start page can be reached from
	/// everywhere, so on the way there the other tabs' panes go too.
	/// </summary>
	internal static Task ToTabAsync(Shell shell, string tab)
	{
		foreach (ShellSection section in shell.CurrentItem?.Items ?? [])
		{
			if (tab != Routes.Plan && section.Route != tab) continue;

			foreach (Page? page in StackOf(section)) (page as PanePage)?.CloseAllPanes();
		}

		return shell.GoToAsync($"//{tab}");
	}

	/// <summary>
	/// Narrow to wide: the pages on the Shell stack become panes of the tab's first page. The popped pages are replaced by
	/// new instances on the same view models (their native views stay behind).
	/// </summary>
	internal static async Task GatherAsync(PanePage top)
	{
		if (IsRearranging || Shell.Current is not { } shell) return;

		List<Page?> stack = StackOf(shell.CurrentItem?.CurrentItem);

		if (stack.Count < 2 || !ReferenceEquals(stack[^1], top) || stack[0] is not PanePage host) return;

		List<PanePage> moving = [.. stack.Skip(1).OfType<PanePage>()];
		List<PanePage> panes = [];

		IsRearranging = true;

		try
		{
			for (int i = 0; i < moving.Count; i++)
			{
				await shell.Navigation.PopAsync(false);
			}

			foreach (PanePage old in moving)
			{
				if (Recreate(old) is { } page)
				{
					old.Retire();
					panes.Add(page);
				}
				else
				{
					old.LeaveForGood();
				}
			}

			host.Gather(panes, top.Capacity);
		}
		finally
		{
			IsRearranging = false;
		}

		DiagnosticLog.Write($"[Panes] wide window: {panes.Count} page(s) beside {host.GetType().Name}");

		host.QueueEvaluation();
	}

	/// <summary>Wide to narrow: the panes become pages on the Shell stack again (new instances, same view models), in order.</summary>
	internal static async Task SpreadAsync(PanePage host)
	{
		if (IsRearranging || Shell.Current is not { } shell) return;

		List<PanePage> moving = host.Spread();

		if (moving.Count == 0) return;

		int pushed = 0;

		IsRearranging = true;

		try
		{
			foreach (PanePage old in moving)
			{
				if (Recreate(old) is not { } page)
				{
					old.LeaveForGood();

					continue;
				}

				old.Retire();
				await shell.Navigation.PushAsync(page, false);
				pushed++;
			}
		}
		finally
		{
			IsRearranging = false;
		}

		DiagnosticLog.Write($"[Panes] narrow window: {pushed} pane(s) back on the stack above {host.GetType().Name}");

		(shell.CurrentPage as PanePage)?.QueueEvaluation();
	}

	/// <summary>
	/// A new instance of a page on the same view model, with its route and the state the page keeps itself. Null when it
	/// cannot be made: that page alone is lost then, not the ones after it.
	/// </summary>
	private static PanePage? Recreate(PanePage old)
	{
		try
		{
			if (IPlatformApplication.Current?.Services is not { } services || PaneRules.Recreate(old, services) is not { } page) return null;

			Routing.SetRoute(page, Routing.GetRoute(old));

			if (old.RecreationQuery is { } query) Deliver(page, query);

			return page;
		}
		catch (Exception ex)
		{
			DiagnosticLog.Write($"[Panes] {old.GetType().Name} not made anew: {ex}");

			return null;
		}
	}

	/// <summary>
	/// The stack of a tab; Shell keeps its root as null, so it is filled in. A tab never opened has no page yet
	/// (<see cref="IShellContentController.Page"/> returns the cache without creating), so nothing is built here.
	/// </summary>
	private static List<Page?> StackOf(ShellSection? section)
	{
		if (section is null) return [];

		List<Page?> stack = [.. section.Stack];

		if (stack.Count > 0 && stack[0] is null && section.CurrentItem is IShellContentController content)
		{
			stack[0] = content.Page;
		}

		return stack;
	}

	/// <summary>The query goes where Shell would put it: the page and its view model.</summary>
	private static void Deliver(PanePage page, IDictionary<string, object> query)
	{
		if (page is IQueryAttributable target)
		{
			target.ApplyQueryAttributes(query);
		}

		if (page.BindingContext is IQueryAttributable model && !ReferenceEquals(model, page))
		{
			model.ApplyQueryAttributes(query);
		}
	}
}
