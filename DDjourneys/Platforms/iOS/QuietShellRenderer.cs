using DDjourneys.Support;
using Microsoft.Maui.Controls.Handlers.Compatibility;
using Microsoft.Maui.Controls.Platform.Compatibility;
using UIKit;

namespace DDjourneys.Platforms.iOS;

/// <summary>
/// Pages change at once, as on Android and Windows (the page's own 80 ms fade is the whole motion). The system's back
/// swipe keeps its movement, because the finger leads it.
/// </summary>
public sealed class QuietShellRenderer : ShellRenderer
{
	protected override IShellSectionRenderer CreateShellSectionRenderer(ShellSection shellSection) => new QuietSectionRenderer(this);

	private sealed class QuietSectionRenderer(IShellContext context) : ShellSectionRenderer(context)
	{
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
