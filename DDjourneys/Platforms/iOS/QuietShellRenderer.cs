using DDjourneys.Support;
using Microsoft.Maui.Controls.Handlers.Compatibility;
using Microsoft.Maui.Controls.Platform.Compatibility;
using Microsoft.Maui.Platform;
using UIKit;

namespace DDjourneys.Platforms.iOS;

/// <summary>
/// Pages change at once, as on Android and Windows (the page's own 80 ms fade is the whole motion). The system's back
/// swipe keeps its movement, because the finger leads it.
/// </summary>
public sealed class QuietShellRenderer : ShellRenderer
{
	protected override IShellSectionRenderer CreateShellSectionRenderer(ShellSection shellSection) => new QuietSectionRenderer(this);

	protected override IShellTabBarAppearanceTracker CreateTabBarAppearanceTracker() => new FloatingTabBar();

	/// <summary>
	/// From iOS 26 on the tab bar is glass that floats over the page: MAUI's opaque fill behind it would hide what scrolls
	/// under it. The chosen tab wears the accent on its word too (MAUI gives the word the page title's colour).
	/// </summary>
	private sealed class FloatingTabBar : SafeShellTabBarAppearanceTracker
	{
		public override void SetAppearance(UITabBarController controller, ShellAppearance appearance)
		{
			base.SetAppearance(controller, appearance);

			UITabBar bar = controller.TabBar;
			UITabBarAppearance look = new(bar.StandardAppearance);

			if (OperatingSystem.IsIOSVersionAtLeast(26))
			{
				look.ConfigureWithDefaultBackground();
				bar.BackgroundColor = null;
			}

			UIColor accent = Theme.ColorOf("Accent", Colors.Black).ToPlatform();
			UIStringAttributes chosen = new() { ForegroundColor = accent };

			foreach (UITabBarItemAppearance item in
				(UITabBarItemAppearance[])[look.StackedLayoutAppearance, look.InlineLayoutAppearance, look.CompactInlineLayoutAppearance])
			{
				item.Selected.IconColor = accent;
				item.Selected.TitleTextAttributes = chosen;
			}

			bar.TintColor = accent;
			bar.StandardAppearance = look;
			bar.ScrollEdgeAppearance = look;
		}
	}

	/// <summary>
	/// A tab's root page is built before it hangs in this controller, so its header's inset was set on the page's own one,
	/// where Shell clears it at the first layout: taken over here, the first frame of a tab stands where it stays.
	/// </summary>
	private sealed class RootRenderer(ShellSection section, IShellContext context) : ShellSectionRootRenderer(section, context)
	{
		public override void ViewDidLoad()
		{
			base.ViewDidLoad();

			if (ChildViewControllers is not [var page, ..]) return;

			AdditionalSafeAreaInsets = page.AdditionalSafeAreaInsets;
			page.AdditionalSafeAreaInsets = UIEdgeInsets.Zero;
		}
	}

	private sealed class QuietSectionRenderer(IShellContext context) : ShellSectionRenderer(context)
	{
		protected override IShellSectionRootRenderer CreateShellSectionRootRenderer(ShellSection shellSection, IShellContext shellContext) =>
			new RootRenderer(shellSection, shellContext);

		/// <summary>The status bar and the notch change inside the turn: the header moves with it, not a pass later.</summary>
		public override void ViewSafeAreaInsetsDidChange()
		{
			base.ViewSafeAreaInsetsDidChange();
			(Shell.Current?.CurrentPage as FramedPage)?.LayOutHeader();
		}

		public override void ViewDidLoad()
		{
			base.ViewDidLoad();

			// The host of open panes has no page below it, so the system offers no swipe: the edge closes the deepest pane.
			View!.AddGestureRecognizer(
				new UIScreenEdgePanGestureRecognizer(static (UIScreenEdgePanGestureRecognizer edge) =>
				{
					if (edge.State == UIGestureRecognizerState.Recognized) Panes.GoBack();
				})
				{
					Edges = UIRectEdge.Left,
					ShouldBegin = static _ => Panes.CanGoBack && Shell.Current?.Navigation.NavigationStack.Count <= 1
				});
		}

		public override void PushViewController(UIViewController viewController, bool animated) =>
			base.PushViewController(viewController, false);

		public override UIViewController PopViewController(bool animated) => base.PopViewController(animated && IsSwiping)!;

		public override UIViewController[] PopToRootViewController(bool animated) => base.PopToRootViewController(false)!;

		/// <summary>UIKit pops through the same method when the finger starts the back swipe; that one must stay animated.</summary>
		private bool IsSwiping =>
			IsLed(InteractivePopGestureRecognizer)
				|| (OperatingSystem.IsIOSVersionAtLeast(26) && IsLed(InteractiveContentPopGestureRecognizer));

		private static bool IsLed(UIGestureRecognizer? gesture) =>
			gesture?.State is UIGestureRecognizerState.Began or UIGestureRecognizerState.Changed;
	}
}
