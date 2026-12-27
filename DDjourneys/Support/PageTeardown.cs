namespace DDjourneys.Support;

/// <summary>
/// Decides when a page is gone for good. In Shell a pushed page stays alive underneath the new
/// one (<see cref="NavigationType.Push"/>); it is gone after a pop, a removal or a replacement.
/// Call from <c>OnNavigatedFrom</c>.
/// <para>
/// A replacement is not always one: Shell reports a TAB SWITCH as <see cref="NavigationType.Replace"/>
/// too (ShellSectionChanged; MAUI source, <c>Shell.SendNavigated</c>), and then the page still stands on
/// its tab - the root of it, or pushed on its stack - and comes back as it is. Such a page has not been
/// left: disposing its view model there left the tab dead on return (no board, no search). So a replaced
/// page counts as gone only when the shell no longer holds it.
/// </para>
/// </summary>
public static class PageTeardown
{
	public static bool IsLeavingForGood(NavigatedFromEventArgs args, Page? page = null)
	{
		return args.NavigationType switch
		{
			NavigationType.Pop or NavigationType.PopToRoot or NavigationType.Remove => true,
			NavigationType.Replace => page is null || !StillInShell(page),
			_ => false
		};
	}

	/// <summary>Disposes the page's view model when the page has been left for good.</summary>
	public static void DisposeIfLeft(NavigatedFromEventArgs args, Page page)
	{
		if (IsLeavingForGood(args, page) && page.BindingContext is DisposableViewModel viewModel)
		{
			viewModel.Dispose();
		}
	}

	private sealed class Entry(FramedPage page)
	{
		public WeakReference<FramedPage> Page { get; } = new(page);

		/// <summary>The page has stood in the shell once (a page that is still being built is not left yet).</summary>
		public bool Seen { get; set; }
	}

	private static readonly List<Entry> Pages = [];

	/// <summary>Every page, so that one left without being told is found (<see cref="Sweep"/>).</summary>
	public static void Track(FramedPage page) => Pages.Add(new Entry(page));

	/// <summary>
	/// After every navigation: a page that stood in the shell and no longer does, and is not lent to a pane, is gone -
	/// also when it was not the page on top (back to the start unwinds the whole stack, and only the top page hears
	/// OnNavigatedFrom). Its view model was never disposed, its subscriptions to app-wide events held it, and with it
	/// the page (a results and a departures page per round in the leak count).
	/// </summary>
	public static void Sweep()
	{
		if (Panes.IsRearranging) return;

		for (int i = Pages.Count - 1; i >= 0; i--)
		{
			Entry entry = Pages[i];

			if (!entry.Page.TryGetTarget(out FramedPage? page))
			{
				Pages.RemoveAt(i);
				continue;
			}

			if (page is PanePage { IsLent: true }) continue;

			if (StillInShell(page))
			{
				entry.Seen = true;
				continue;
			}

			if (!entry.Seen) continue;

			Pages.RemoveAt(i);

			try { page.OnLeftUnseen(); }
			catch (Exception ex) { DDjourneys.Core.Diagnostics.DiagnosticLog.Write($"[Page] letting {page.GetType().Name} go failed: {ex.Message}"); }
		}
	}

	/// <summary>Whether a tab of the shell still holds the page: as a tab's own page, or on a tab's stack.</summary>
	private static bool StillInShell(Page page)
	{
		try
		{
			if (Shell.Current is not { } shell) return false;

			foreach (ShellItem item in shell.Items)
			{
				foreach (ShellSection section in item.Items)
				{
					if (section.Stack.Contains(page)) return true;

					foreach (ShellContent content in section.Items)
					{
						// The cached page only: asking must never create a tab's page.
						if (ReferenceEquals(((IShellContentController)content).Page, page)) return true;
					}
				}
			}
		}
		catch (Exception ex)
		{
			DDjourneys.Core.Diagnostics.DiagnosticLog.Write($"[Page] looking for a page in the shell failed: {ex.Message}");
		}

		return false;
	}
}
