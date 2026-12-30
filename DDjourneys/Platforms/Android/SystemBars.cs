using Android.App;
using Android.Graphics.Drawables;
using Android.Views;
using AndroidX.Core.View;
using CommunityToolkit.Maui.Core;
using CommunityToolkit.Maui.Core.Platform;
using DDjourneys.Core.Diagnostics;
using Microsoft.Maui.Platform;

namespace DDjourneys.Platforms.Android;

/// <summary>
/// Status and navigation bar: they carry the page background of the palette in effect (never a fixed
/// colour from the native theme), with icon colours that stay legible on it. The Community Toolkit's
/// <see cref="StatusBar"/> does the status bar (it also covers the edge-to-edge window of Android 15+);
/// the window and decor background are painted too, so whatever shows behind a bar follows the palette.
/// </summary>
internal static class SystemBars
{
	/// <summary>What the bars wear and on which activity: the start asks three times for the same.</summary>
	private static (WeakReference<Activity>? Activity, Color? Color, bool IsDark) _worn;

	/// <param name="again">The system may have painted over it: also when nothing changed here.</param>
	public static void Apply(Activity? activity, bool isDark, bool again = false)
	{
		if (activity?.Window is null) return;

		if (MainThread.IsMainThread) ApplyNow(activity, isDark, again);
		else MainThread.BeginInvokeOnMainThread(() => ApplyNow(activity, isDark, again));
	}

	private static void ApplyNow(Activity activity, bool isDark, bool again)
	{
		if (activity.Window is not { } window) return;

		Color color = Support.Theme.BarColor;

		if (!again && _worn.IsDark == isDark && color.Equals(_worn.Color) && _worn.Activity?.TryGetTarget(out Activity? worn) == true && ReferenceEquals(worn, activity)) return;

		global::Android.Graphics.Color native = color.ToPlatform();

		try
		{
			window.SetBackgroundDrawable(new ColorDrawable(native));
			window.DecorView.SetBackgroundColor(native);

			StatusBar.SetColor(color);
			StatusBar.SetStyle(isDark ? StatusBarStyle.LightContent : StatusBarStyle.DarkContent);

#pragma warning disable CA1422, CS0618 // set*BarColor is deprecated from API 35 (edge-to-edge) but still needed below it
			window.SetStatusBarColor(native);
			window.SetNavigationBarColor(native);
#pragma warning restore CA1422, CS0618

			if (OperatingSystem.IsAndroidVersionAtLeast(29))
			{
#pragma warning disable CA1422 // obsolete from API 35, still the way to switch the scrim off below it
				window.NavigationBarContrastEnforced = false;
				window.StatusBarContrastEnforced = false;
#pragma warning restore CA1422
			}

			if (WindowCompat.GetInsetsController(window, window.DecorView) is { } controller)
			{
				controller.AppearanceLightStatusBars = !isDark;
				controller.AppearanceLightNavigationBars = !isDark;
			}

			// The bar of a desktop window (Android 15): the page's colour goes on behind it, its buttons stay legible.
			if (OperatingSystem.IsAndroidVersionAtLeast(35))
			{
				const WindowInsetsControllerAppearance Caption =
					WindowInsetsControllerAppearance.TransparentCaptionBarBackground | WindowInsetsControllerAppearance.LightCaptionBars;

				window.InsetsController?.SetSystemBarsAppearance(
					(int)(isDark ? WindowInsetsControllerAppearance.TransparentCaptionBarBackground : Caption), (int)Caption);
			}

			_worn = (new(activity), color, isDark);
		}
		catch (Exception ex) { DiagnosticLog.Write($"System bars styling failed: {ex.Message}"); }
	}
}
