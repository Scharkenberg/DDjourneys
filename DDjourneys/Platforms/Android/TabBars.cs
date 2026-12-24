using Android.App;
using Android.Content.Res;
using Android.Views;
using AndroidX.Activity;
using DDjourneys.Core.Diagnostics;
using Google.Android.Material.BottomNavigation;
using Microsoft.Maui.Graphics;
using Microsoft.Maui.Platform;

namespace DDjourneys.Platforms.Android;

/// <summary>
/// The phone's bottom tab bar. Its colours follow the palette through the shell appearance like every other
/// surface (the Shell style in Controls.xaml; the app's own <see cref="Support.Theme"/> writes those resources),
/// with one exception: Material's pill behind the active tab's icon, which no Shell property reaches. This
/// colours it with the palette's soft accent - the fill of a selected chip - and follows every theme change.
/// </summary>
internal static class TabBars
{
	public static void Watch(ComponentActivity activity)
	{
		// MAUI resets the pill to Material's colorSecondaryContainer (the lavender of the default theme) on every
		// shell appearance change (ShellItemHandler.OnAppearanceChanged -> BottomNavigationViewUtils.UpdateActiveIndicatorColor).
		// This listens to the same announcement with the same pivot and puts the palette's colour back, posted so it lands
		// behind MAUI's own reset whichever of the two is asked first.
		void PutBack() => activity.Window?.DecorView?.Post(() => Apply(activity));
		void OnTheme(object? sender, EventArgs e) => PutBack();

		var follower = new Follower(PutBack);
		IShellController? shell = Support.TabRoots.Enabled ? Shell.Current : null;

		Support.Theme.Changed += OnTheme;
		shell?.AddAppearanceObserver(follower, Shell.Current.CurrentItem);

		// The activity can be recreated: the old followers stop listening.
		activity.Lifecycle.AddObserver(new LifecycleEnd(() =>
		{
			Support.Theme.Changed -= OnTheme;
			shell?.RemoveAppearanceObserver(follower);
		}));
	}

	/// <summary>
	/// Colours the pill behind the active tab's icon. Safe to call at any time: while the shell's bottom bar does
	/// not exist yet (or on a form factor without tabs), this does nothing.
	/// </summary>
	public static void Apply(Activity? activity)
	{
		if (!MainThread.IsMainThread)
		{
			MainThread.BeginInvokeOnMainThread(() => Apply(activity));

			return;
		}

		// Only the phone has tabs: elsewhere the search would walk the whole window after every navigation.
		if (!Support.TabRoots.Enabled) return;

		try
		{
			// The bar is found once and kept while it stays in the window: this runs after every navigation now.
			if (!LastBar.TryGetTarget(out BottomNavigationView? bar) || bar.Handle == IntPtr.Zero || !bar.IsAttachedToWindow)
			{
				if (Find(activity?.Window?.DecorView) is not { } found) return;

				bar = found;
				LastBar.SetTarget(bar);
			}

			int pill = Support.Theme.ColorOf("AccentSoft", Colors.Transparent).ToPlatform().ToArgb();

			if (bar.ItemActiveIndicatorColor?.DefaultColor != pill)
			{
				bar.ItemActiveIndicatorColor = ColorStateList.ValueOf(new global::Android.Graphics.Color(pill));
			}
		}
		catch (Exception ex) { DiagnosticLog.Write($"Tab bar styling failed: {ex.Message}"); }
	}

	private static readonly WeakReference<BottomNavigationView> LastBar = new(null!);

	private static BottomNavigationView? Find(global::Android.Views.View? view)
	{
		if (view is BottomNavigationView bar) return bar;

		if (view is ViewGroup group)
		{
			for (int i = 0; i < group.ChildCount; i++)
			{
				if (Find(group.GetChildAt(i)) is { } found) return found;
			}
		}

		return null;
	}

	private sealed class Follower(Action changed) : IAppearanceObserver
	{
		public void OnAppearanceChanged(ShellAppearance appearance) => changed();
	}
}
