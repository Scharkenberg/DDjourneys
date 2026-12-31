using CoreAnimation;
using DDjourneys.Core.Diagnostics;
using DDjourneys.Support;
using Microsoft.Maui.Controls.Handlers.Compatibility;
using Microsoft.Maui.Controls.Platform.Compatibility;
using Microsoft.Maui.Platform;
using UIKit;

namespace DDjourneys.Platforms.iOS;

/// <summary>
/// Pages blend into each other in 100 ms instead of sliding (<see cref="QuietSectionRenderer.Blend"/>). The system's back
/// swipe keeps its movement, because the finger leads it.
/// </summary>
public sealed class QuietShellRenderer : ShellRenderer
{
	protected override IShellSectionRenderer CreateShellSectionRenderer(ShellSection shellSection) => new QuietSectionRenderer(this);

	protected override IShellTabBarAppearanceTracker CreateTabBarAppearanceTracker() => new FloatingTabBar();

	protected override IShellItemRenderer CreateShellItemRenderer(ShellItem item) => new ItemRenderer(this) { ShellItem = item };

	/// <summary>A tap on the tab in front leads to its first page; UIKit's own way there leaves Shell's stack behind.</summary>
	private sealed class ItemRenderer(IShellContext context) : ShellItemRenderer(context)
	{
		public override void ViewDidLoad()
		{
			base.ViewDidLoad();

			if (ShouldSelectViewController is not { } select) return;

			ShouldSelectViewController = (bar, tab) =>
			{
				if (!ReferenceEquals(tab, SelectedViewController)) return select(bar, tab);

				if (ShellItem.CurrentItem is { } section) _ = TabRoots.ToRootAsync(section);

				return false;
			};
		}
	}

	/// <summary>
	/// From iOS 26 on the tab bar is glass that floats over the page: MAUI's opaque fill behind it would hide what scrolls
	/// under it. The chosen tab wears the accent on its word too (MAUI gives the word the page title's colour).
	/// </summary>
	private sealed class FloatingTabBar : SafeShellTabBarAppearanceTracker
	{
		private UIUserInterfaceSizeClass _height;

		/// <summary>
		/// After a turn UIKit gives the bar its new height (64 sideways) but leaves it where the higher one began (83): it stood
		/// 19 points above the bottom. It is measured again once per turn, and put back to the bottom whenever it is off it.
		/// </summary>
		public override void UpdateLayout(UITabBarController controller)
		{
			base.UpdateLayout(controller);

			CoreGraphics.CGRect frame = controller.TabBar.Frame;
			nfloat bottom = controller.View!.Bounds.Height;

			if (frame.Height > 0 && frame.Height < bottom && frame.Y > bottom / 2 && Math.Abs(frame.Bottom - bottom) > 0.5)
			{
				frame.Y = bottom - frame.Height;
				controller.TabBar.Frame = frame;
			}

			UIUserInterfaceSizeClass height = controller.TraitCollection.VerticalSizeClass;

			if (height == _height) return;

			_height = height;
			Log("turned");

			controller.TabBar.InvalidateIntrinsicContentSize();
			controller.TabBar.SetNeedsLayout();
			controller.View!.SetNeedsLayout();

			if (DiagnosticLog.Enabled) Application.Current?.Dispatcher.DispatchDelayed(TimeSpan.FromSeconds(1), () => Log("1 s later"));

			void Log(string when)
			{
				if (controller.ViewIfLoaded is not { } view) return;

				UITabBar bar = controller.TabBar;

				DiagnosticLog.Write(
					$"[UI] tab bar {when}: y {(double)bar.Frame.Y:F0}, height {(double)bar.Frame.Height:F0} of {(double)view.Bounds.Height:F0}, "
					+ $"wants {(double)bar.SizeThatFits(view.Bounds.Size).Height:F0}, insets bar {(double)bar.SafeAreaInsets.Bottom:F0}, "
					+ $"view {(double)view.SafeAreaInsets.Bottom:F0}, window {(double)(view.Window?.SafeAreaInsets.Bottom ?? 0):F0}, "
					+ $"added {(double)controller.AdditionalSafeAreaInsets.Bottom:F0}");
			}
		}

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
	/// A tab's root page is built before it hangs in this controller, so its header's inset went to the page's own one, where
	/// Shell has cleared it by now: set again here, on this one, the first frame of a tab stands where it stays.
	/// </summary>
	private sealed class RootRenderer(ShellSection section, IShellContext context) : ShellSectionRootRenderer(section, context)
	{
		private readonly ShellSection _section = section;

		public override void ViewDidLoad()
		{
			base.ViewDidLoad();

			((_section.CurrentItem as IShellContentController)?.Page as FramedPage)?.LayOutHeader();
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

		/// <summary>The panes that will fit stand before the turn's first layout (as on Android).</summary>
		public override void ViewWillTransitionToSize(CoreGraphics.CGSize toSize, IUIViewControllerTransitionCoordinator coordinator)
		{
			(Shell.Current?.CurrentPage as PanePage)?.Expect(toSize.Width);
			base.ViewWillTransitionToSize(toSize, coordinator);
		}

		public override void ViewDidLoad()
		{
			base.ViewDidLoad();

			// No page wears Shell's title bar: it is gone before a tab's first page is laid out, not after (FramedPage).
			SetNavigationBarHidden(true, false);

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

		/// <summary>
		/// The page in front goes over into the next one. Core Animation does it with the finished frames of both: nothing waits
		/// for MAUI's <c>Loaded</c>, nothing is hidden.
		/// </summary>
		private void Blend()
		{
			if (!Motion.Enabled || Panes.IsRearranging) return;

			View!.Layer.AddAnimation(new CATransition { Type = CAAnimation.TransitionFade, Duration = 0.1 }, "page");
		}

		public override void PushViewController(UIViewController viewController, bool animated)
		{
			// Also called while the renderer is made, for a tab's root page.
			if (ViewControllers is { Length: > 0 }) Blend();
			base.PushViewController(viewController, false);
		}

		/// <summary>
		/// UIKit pops through the same method when the finger starts the back swipe. That one stays animated, whatever the
		/// Animations switch says (<see cref="Motion.Enabled"/>): the finger moves the page.
		/// </summary>
		public override UIViewController PopViewController(bool animated)
		{
			if (!IsSwiping)
			{
				Blend();
				return base.PopViewController(false)!;
			}

			UIView.AnimationsEnabled = true;
			UIViewController left = base.PopViewController(animated)!;
			this.GetTransitionCoordinator()?.AnimateAlongsideTransition(static _ => { }, static _ => UIView.AnimationsEnabled = Motion.Enabled);

			return left;
		}

		public override UIViewController[] PopToRootViewController(bool animated)
		{
			Blend();
			return base.PopToRootViewController(false)!;
		}

		private bool IsSwiping =>
			IsLed(InteractivePopGestureRecognizer)
				|| (OperatingSystem.IsIOSVersionAtLeast(26) && IsLed(InteractiveContentPopGestureRecognizer));

		private static bool IsLed(UIGestureRecognizer? gesture) =>
			gesture?.State is UIGestureRecognizerState.Began or UIGestureRecognizerState.Changed;
	}
}
