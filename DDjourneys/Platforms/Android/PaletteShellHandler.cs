using Android.Content.Res;
using DDjourneys.Support;
using Google.Android.Material.BottomNavigation;
using Microsoft.Maui.Controls.Handlers;
using Microsoft.Maui.Controls.Platform.Compatibility;
using Microsoft.Maui.Platform;

namespace DDjourneys.Platforms.Android;

/// <summary>
/// The phone's tab bar takes its colours from the shell appearance (the Shell style in Controls.xaml), except
/// Material's pill behind the active icon, which no Shell property reaches. MAUI resets it to Material's lavender on
/// every appearance change and asks the tracker for the other colours in the same call: the pill gets the palette's
/// soft accent there, so the lavender is never drawn.
/// </summary>
internal sealed partial class PaletteShellHandler : ShellHandler
{
	protected override IShellBottomNavViewAppearanceTracker CreateBottomNavViewAppearanceTracker(ShellItem shellItem) =>
		new PillTracker(this, shellItem);

	private sealed class PillTracker(IShellContext context, ShellItem item) : ShellBottomNavViewAppearanceTracker(context, item)
	{
		private BottomNavigationView? _bar;
		private bool _following;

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
			_bar = bar;
			Theme.Follow(OnTheme, ref _following, true);

			int pill = Theme.ColorOf("AccentSoft", Colors.Transparent).ToPlatform().ToArgb();

			if (bar.ItemActiveIndicatorColor?.DefaultColor != pill)
			{
				bar.ItemActiveIndicatorColor = ColorStateList.ValueOf(new global::Android.Graphics.Color(pill));
			}
		}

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
			_bar = null;
		}

		protected override void Dispose(bool disposing)
		{
			if (disposing) Unfollow();

			base.Dispose(disposing);
		}
	}
}
