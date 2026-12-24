using Android.Content;
using Android.Views.InputMethods;
using DDjourneys.Support;
using Microsoft.Maui.Controls.Handlers;

namespace DDjourneys.Platforms.Android;

/// <summary>
/// Tabs change at once on Android, like pushed pages (Resources/anim) and Windows (<c>QuietShellSectionHandler</c>):
/// MAUI's shell item keeps its tabs in a ViewPager2 and scrolls to the chosen one, so the whole page, header
/// included, slid sideways. A field of the tab that is left gives up the focus and the keyboard: its page stays
/// alive in the pager, and typed text went into the hidden field.
/// </summary>
internal sealed partial class QuietShellItemHandler : ShellItemHandler
{
	protected override void OnSectionChanged(ShellSection shellSection, bool animate)
	{
		if (Microsoft.Maui.ApplicationModel.Platform.CurrentActivity?.CurrentFocus is { } focused)
		{
			(focused.Context?.GetSystemService(Context.InputMethodService) as InputMethodManager)
				?.HideSoftInputFromWindow(focused.WindowToken, HideSoftInputFlags.None);
			focused.ClearFocus();
		}
		base.OnSectionChanged(shellSection, animate: false);
	}

	/// <summary>A tap on the tab one is on goes back to its first page. MAUI only offers the hook.</summary>
	protected override void OnTabReselected(ShellSection shellSection) => _ = TabRoots.ToRootAsync(shellSection);
}
