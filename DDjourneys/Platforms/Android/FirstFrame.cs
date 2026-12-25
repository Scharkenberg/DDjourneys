using AndroidX.Core.View;

namespace DDjourneys.Platforms.Android;

/// <summary>
/// The first frame of a page stands where the page stays. MAUI skips a view without a size when it hands out the system
/// bars' insets (<c>SafeAreaExtensions.ApplyAdjustedSafeAreaInsetsPx</c>, 11.0.20) and asks again after its first layout:
/// every new page was laid out and drawn once with its header under the status bar and then jumped down by its height.
/// So the frame gets the bars' insets before it is measured for the first time; MAUI's own pass follows and has the last
/// word (it sets the same values again).
/// </summary>
internal static class FirstFrame
{
	public static void KeepOffTheBars(Layout frame)
	{
		if (frame.Handler?.PlatformView is not global::Android.Views.View view) return;
		if (Microsoft.Maui.ApplicationModel.Platform.CurrentActivity?.Window?.DecorView is not { } window) return;
		if (ViewCompat.GetRootWindowInsets(window) is not { } insets) return;

		AndroidX.Core.Graphics.Insets? bars =
			insets.GetInsets(WindowInsetsCompat.Type.SystemBars() | WindowInsetsCompat.Type.DisplayCutout());

		// Not the bottom: the tab bar covers it where there is one.
		if (bars is not null) view.SetPadding(bars.Left, bars.Top, bars.Right, 0);
	}
}
