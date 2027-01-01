using DDjourneys.Core.Diagnostics;

namespace DDjourneys.Support;

/// <summary>
/// Navigation between pages, with one rule: every page opens beside the page that asked for it (see <see cref="PanePage"/>),
/// where there is no room in its place. So a turned phone or a resized window only shows more or fewer of the open pages.
/// iOS pushes in a narrow window, for UIKit's back swipe, and those pages become panes when the window gets wide.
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

		if (IsRearranging || shell.CurrentPage is not PanePage host || Pushes(host))
		{
			await shell.GoToAsync(route, parameters);

			return;
		}

		// Nobody's page (the planner's bell) that is already open: it comes into view, nothing is opened twice.
		for (int i = host.PaneCount; from is null && parameters.Count == 0 && i > 0; i--)
		{
			if (host.PageAt(i).OpenedAs != route) continue;

			if (host.PaneCount - i >= host.Capacity) host.CloseFrom(i + 1);

			return;
		}

		int index = host.IndexOf(from) is >= 0 and int asking ? asking : host.PaneCount;

		// What the tap asks for already stands there.
		if (parameters.Count == 0 && index < host.PaneCount && host.PageAt(index + 1).OpenedAs == route) return;

		if (Routing.GetOrCreateContent(route, IPlatformApplication.Current?.Services) is not PanePage page) return;

		Deliver(page, parameters);
		host.Open(page, index);
	}

	/// <summary>Whether a page opened from <paramref name="host"/> is a push. Once there are panes the next page is one too, whatever the width.</summary>
	private static bool Pushes(PanePage host) => OperatingSystem.IsIOS() && !host.IsWide && host.PaneCount == 0;

	/// <summary>
	/// The page <paramref name="from"/> is done (a place search, a pick map): it closes, with everything opened from it, and
	/// its answer goes to the page it was opened from. Where that page asks on (<see cref="PanePage.NextQuestion"/>), the
	/// search stays and takes the next question: nothing closes, the page under it is not seen in between.
	/// </summary>
	public static async Task ReturnAsync(object from, ShellNavigationQueryParameters? answer = null)
	{
		if (Shell.Current is not { } shell) return;

		if (shell.CurrentPage is PanePage host)
		{
			int index = host.IndexOf(from);

			// The page has gone meanwhile (back, while it still asked something): what stands there now is not its to close.
			if (index < 0) return;

			PanePage page = host.PageAt(index);
			PanePage? asker = index > 0 ? host.PageAt(index - 1) : StackOf(shell.CurrentItem?.CurrentItem) is [.., PanePage under, _] ? under : null;

			if (answer is not null && page.OpenedAs == Routes.PlaceSearch && asker?.NextQuestion(answer) is { } next)
			{
				if (host.PaneCount > index) host.CloseFrom(index + 1);

				Motion.QuietEntrances(400);
				PressFeedback.Settle();
				Deliver(page, next);

				return;
			}

			page.OnReturning();

			if (index == 0)
			{
				await (answer is null ? shell.GoToAsync("..") : shell.GoToAsync("..", answer));

				return;
			}

			host.CloseFrom(index);
			if (answer is not null) Deliver(asker!, answer);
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

#if IOS
	/// <summary>
	/// Narrow to wide: the pages on the Shell stack become panes of the tab's first page, as new instances on the same
	/// view models (their native views stay behind). They stand there before the old ones go, so the first page is never seen
	/// without them, and all in one go: a turn that is about to begin (<see cref="PanePage.Expect"/>) already shows the panes.
	/// </summary>
	internal static void Gather(PanePage top, int capacity)
	{
		if (IsRearranging || Shell.Current is not { } shell) return;

		List<Page?> stack = StackOf(shell.CurrentItem?.CurrentItem);

		if (stack.Count < 2 || !ReferenceEquals(stack[^1], top) || stack[0] is not PanePage host) return;
		if ((top.Handler as IPlatformViewHandler)?.ViewController?.NavigationController is not { } native) return;

		List<PanePage> moving = [.. stack.Skip(1).OfType<PanePage>()];
		List<PanePage> panes = [];

		long began = Environment.TickCount64;
		IsRearranging = true;

		try
		{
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

			host.Gather(panes, capacity);

			// UIKit's own way to the root, which Shell follows at once; its own would begin a turn of the UI loop later, with the
			// old page on screen at the new width.
			native.PopToRootViewController(false);
		}
		finally
		{
			IsRearranging = false;
		}

		DiagnosticLog.Write($"[Panes] wide window: {panes.Count} page(s) beside {host.GetType().Name} in {Environment.TickCount64 - began} ms");

		host.QueueEvaluation();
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

			page.OpenedAs = old.OpenedAs;

			if (old.RecreationQuery is { } query) Deliver(page, query);

			return page;
		}
		catch (Exception ex)
		{
			DiagnosticLog.Write($"[Panes] {old.GetType().Name} not made anew: {ex}");

			return null;
		}
	}
#endif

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
