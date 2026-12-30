using Android.Content.Res;
using DDjourneys.Support;
using Google.Android.Material.BottomNavigation;
using Google.Android.Material.Navigation;
using Microsoft.Maui.Controls.Handlers;
using Microsoft.Maui.Controls.Platform.Compatibility;
using Microsoft.Maui.Platform;

namespace DDjourneys.Platforms.Android;

/// <summary>
/// The tab bar takes its colours from the shell appearance (the Shell style in Controls.xaml), except
/// Material's pill behind the active icon, which no Shell property reaches. MAUI resets it to Material's lavender on
/// every appearance change and asks the tracker for the other colours in the same call: the pill gets the palette's
/// soft accent there, so the lavender is never drawn. In a low window (a phone on its side) the names stand beside
/// their icons and the bar is little more than half as tall.
/// </summary>
internal sealed partial class PaletteShellHandler : ShellHandler
{
	protected override IShellBottomNavViewAppearanceTracker CreateBottomNavViewAppearanceTracker(ShellItem shellItem) =>
		new PillTracker(this, shellItem);

	private static PillTracker? _shown;

	/// <summary>The window has another size: the activity is not recreated, so nobody else tells the bar.</summary>
	internal static void WindowChanged() => _shown?.Fit();

	private sealed class PillTracker(IShellContext context, ShellItem item) : ShellBottomNavViewAppearanceTracker(context, item)
	{
		private BottomNavigationView? _bar;
		private bool _following;
		private (int Height, int PaddingTop)? _tall;

		public override void SetAppearance(BottomNavigationView bottomView, IShellAppearanceElement appearance)
		{
			base.SetAppearance(bottomView, appearance);
			Paint(bottomView);
		}

		public override void ResetAppearance(BottomNavigationView bottomView)
		{
			base.ResetAppearance(bottomView);
			Paint(bottomView);
		}

		private void Paint(BottomNavigationView bar)
		{
			if (_bar != bar)
			{
				_bar?.ViewAttachedToWindow -= OnAttached;
				bar.ViewAttachedToWindow += OnAttached;
				_bar = bar;
			}

			_shown = this;
			Theme.Follow(OnTheme, ref _following, true);
			Fit();
			Letter(bar);

			int pill = Theme.ColorOf("AccentSoft", Colors.Transparent).ToPlatform().ToArgb();

			if (bar.ItemActiveIndicatorColor?.DefaultColor != pill)
			{
				bar.ItemActiveIndicatorColor = ColorStateList.ValueOf(new global::Android.Graphics.Color(pill));
			}
		}

		// Material's own names stand in the system's font and widely set, beside pages in the font the user chose.
		private static void Letter(global::Android.Views.ViewGroup group)
		{
			if (IPlatformApplication.Current?.Services.GetService<IFontManager>() is not { } fonts) return;

			Walk(group, fonts.GetTypeface(Microsoft.Maui.Font.OfSize(FontCatalog.Families(Theme.Font).Semibold, 12)));

			static void Walk(global::Android.Views.ViewGroup group, global::Android.Graphics.Typeface? face)
			{
				for (int i = 0; i < group.ChildCount; i++)
				{
					if (group.GetChildAt(i) is global::Android.Widget.TextView name)
					{
						if (!Equals(name.Typeface, face)) name.Typeface = face;
						if (name.LetterSpacing != 0) name.LetterSpacing = 0;
					}
					else if (group.GetChildAt(i) is global::Android.Views.ViewGroup inner)
					{
						Walk(inner, face);
					}
				}
			}
		}

		public void Fit()
		{
			if (_bar is not { Resources: { Configuration: { } window, DisplayMetrics: { } metrics } } bar) return;

			_tall ??= (bar.MinimumHeight, bar.ItemPaddingTop);

			// Four names beside their icons need about 160 dp each, more with larger text.
			bool low = window.ScreenHeightDp < 600 && window.ScreenWidthDp >= 640 * Math.Max(1, window.FontScale);
			int gravity = low ? NavigationBarView.ItemIconGravityStart : NavigationBarView.ItemIconGravityTop;

			int height = low ? (int)(44 * metrics.Density) : _tall.Value.Height;

			LeaveRoom(bar, height);

			if (bar.ItemIconGravity == gravity) return;

			bar.ItemIconGravity = gravity;
			bar.ItemGravity = low ? NavigationBarView.ItemGravityCenter : NavigationBarView.ItemGravityTopCenter;
			bar.ItemActiveIndicatorExpandedHeight = (int)(36 * metrics.Density);

			// After the gravity: the items place their content anew only when this one changes.
			bar.ItemPaddingTop = low ? 0 : _tall.Value.PaddingTop;

			// The row of items took the bar's own minimum when the bar was made, and keeps it.
			bar.SetMinimumHeight(height);

			for (int i = 0; i < bar.ChildCount; i++)
			{
				if (bar.GetChildAt(i) is global::Android.Views.ViewGroup items) items.SetMinimumHeight(height);
			}
		}

		// MAUI keeps Material's 80 dp free under the pages, whatever the bar takes (TabbedViewManager.SetTabLayout). It does so
		// before the bar goes into the window, so the attached bar has the last word. No other neighbour has such a margin.
		private static void LeaveRoom(global::Android.Views.View bar, int height)
		{
			while (bar.Parent is global::Android.Views.View parent and not AndroidX.CoordinatorLayout.Widget.CoordinatorLayout) bar = parent;

			if (bar.Parent is not global::Android.Views.ViewGroup frame) return;

			for (int i = 0; i < frame.ChildCount; i++)
			{
				if (frame.GetChildAt(i) is { LayoutParameters: global::Android.Views.ViewGroup.MarginLayoutParams { BottomMargin: > 0 } room } pages
					&& pages != bar && room.BottomMargin != height)
				{
					room.BottomMargin = height;
					pages.LayoutParameters = room;
				}
			}
		}

		private void OnAttached(object? sender, global::Android.Views.View.ViewAttachedToWindowEventArgs e) => Fit();

		// The palette is written key by key: the shell may announce its new colours before the soft accent is in.
		private void OnTheme(object? sender, EventArgs e)
		{
			if (_bar is { IsAttachedToWindow: true } bar) Paint(bar);
			else Unfollow();
		}

		// A bar that is gone (the activity was recreated) stops listening; the next appearance change follows again.
		private void Unfollow()
		{
			Theme.Follow(OnTheme, ref _following, false);
			_bar?.ViewAttachedToWindow -= OnAttached;
			_bar = null;
			if (_shown == this) _shown = null;
		}

		protected override void Dispose(bool disposing)
		{
			if (disposing) Unfollow();

			base.Dispose(disposing);
		}
	}
}
