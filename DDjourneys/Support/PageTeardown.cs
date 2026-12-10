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
		ArgumentNullException.ThrowIfNull(args);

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
		ArgumentNullException.ThrowIfNull(page);

		if (IsLeavingForGood(args, page) && page.BindingContext is IDisposable disposable)
		{
			disposable.Dispose();
		}
	}

	/// <summary>Whether a tab of the shell still holds the page: as a tab's own page, or on a tab's stack.</summary>
	private static bool StillInShell(Page page)
	{
		try
		{
			if (Shell.Current is not { } shell)
			{
				return false;
			}

			foreach (ShellItem item in shell.Items)
			{
				foreach (ShellSection section in item.Items)
				{
					if (section.Stack.Contains(page))
					{
						return true;
					}

					foreach (ShellContent content in section.Items)
					{
						// The cached page only: asking must never create a tab's page.
						if (ReferenceEquals(((IShellContentController)content).Page, page))
						{
							return true;
						}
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
