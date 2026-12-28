using Microsoft.Maui.Controls.Platform.Compatibility;
using UIKit;

namespace DDjourneys.Platforms.iOS;

/// <summary>
/// The page header lies over the page's body. Its height is added to the safe area, so UIKit starts what scrolls below the
/// header and lets it run on under it (scroll bar and pull-to-refresh included), and what does not scroll keeps off it.
/// </summary>
internal static class HeaderInset
{
	/// <summary>What the window of a view keeps free: status bar, notch (nothing while there is no window yet).</summary>
	public static UIEdgeInsets OfWindow(VisualElement view)
	{
		if ((view.Handler?.PlatformView as UIView)?.Window is { } own) return own.SafeAreaInsets;

		foreach (UIScene scene in UIApplication.SharedApplication.ConnectedScenes)
		{
			if (scene is UIWindowScene { Windows: [var window, ..] }) return window.SafeAreaInsets;
		}

		return UIEdgeInsets.Zero;
	}

	/// <summary>
	/// What the window buttons of iPadOS 26 take of the header's leading end: they lie over the app's own top corner. The
	/// same question also answers with the round corner of the display (some 20 points), which the header needs no room for.
	/// </summary>
	public static double OfWindowButtons(VisualElement view)
	{
		if (!OperatingSystem.IsIOSVersionAtLeast(26) || view.Handler?.PlatformView is not UIView { Window: not null } native) return 0;
		if (native.TraitCollection.UserInterfaceIdiom != UIUserInterfaceIdiom.Pad) return 0;

		double taken = native.GetEdgeInsets(UIViewLayoutRegion.CreateSafeAreaLayoutRegion(UIViewLayoutRegionAdaptivityAxis.Horizontal)).Left - native.SafeAreaInsets.Left;

		return taken > 32 ? taken : 0;
	}

	public static void Set(Page page, double height)
	{
		if ((page.Handler as IPlatformViewHandler)?.ViewController is not { } controller) return;

		// Shell keeps the value of a tab's root page at zero (ShellSectionRootRenderer, for its own top tabs), at every
		// layout: there the controller around the page carries it.
		if (controller.ParentViewController is ShellSectionRootRenderer root) controller = root;

		if (Math.Abs(controller.AdditionalSafeAreaInsets.Top - height) < 0.1) return;

		controller.AdditionalSafeAreaInsets = new UIEdgeInsets((nfloat)height, 0, 0, 0);
	}
}
