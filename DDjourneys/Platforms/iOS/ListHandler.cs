using DDjourneys.Core.Diagnostics;
using Microsoft.Maui.Controls.Handlers.Items2;
using Microsoft.Maui.Handlers;
using Microsoft.Maui.Platform;
using UIKit;

namespace DDjourneys.Platforms.iOS;

/// <summary>
/// MAUI takes offset 0 for the top of a list and puts it there when its layout or source is replaced, or after a refresh of
/// what is no higher than its view. Ours start below the header (<see cref="HeaderInset"/>): at 0 the first card was hidden
/// under it. No finger stops at exactly 0, so whatever stands there at rest goes back to its real top.
/// </summary>
internal sealed class ListHandler : CollectionViewHandler2
{
	public ListHandler() : base(Mapper) { }

	/// <summary>The pages that scroll without a list: only a refresh moves them.</summary>
	public static void Install() =>
		RefreshViewHandler.Mapper.AppendToMapping(nameof(IRefreshView.IsRefreshing), (handler, view) =>
		{
			if (!view.IsRefreshing) KeepTop(handler.PlatformView.RefreshControl.Superview as UIScrollView);
		});

	protected override ItemsViewController2<ReorderableItemsView> CreateController(ReorderableItemsView itemsView, UICollectionViewLayout layout) =>
		new Controller2(itemsView, layout);

	/// <summary>What stands at its top when header or status bar change their height (a turned phone) stays there; UIKit leaves the offset as it was.</summary>
	internal static void FollowTop(UIScrollView list, ref nfloat top)
	{
		nfloat before = top;
		top = list.SafeAreaInsets.Top;

		if (top == before || Math.Abs(list.ContentOffset.Y + before) > 0.5 || list.Tracking || list.Decelerating) return;

		list.ContentOffset = new CoreGraphics.CGPoint(list.ContentOffset.X, -list.AdjustedContentInset.Top);
	}

	private static void KeepTop(UIScrollView? list)
	{
		if (list is null || list.ContentOffset.Y != 0 || list.AdjustedContentInset.Top <= 0) return;
		if (list.Tracking || list.Dragging || list.Decelerating) return;

		DiagnosticLog.Write($"[UI] list back to its top, {(double)list.AdjustedContentInset.Top:F0} above offset 0");
		list.ContentOffset = new CoreGraphics.CGPoint(list.ContentOffset.X, -list.AdjustedContentInset.Top);
	}

	private sealed class Controller2(ReorderableItemsView view, UICollectionViewLayout layout) : ReorderableItemsViewController2<ReorderableItemsView>(view, layout)
	{
		protected override UICollectionViewDelegateFlowLayout CreateDelegator() => new Delegator2(ItemsViewLayout, this);

		public override void ViewDidLoad()
		{
			base.ViewDidLoad();
			View!.AddSubview(new Scout(this) { Hidden = true });
		}

		/// <summary>
		/// MAUI never tells UIKit whose controller this is, and a view with a controller of its own gets the safe area only
		/// through that one's parent: on a pushed page the list knew neither header nor tab bar. It belongs to the page it is
		/// shown on, and to none while it is off screen, when it may move to another page's pane.
		/// </summary>
		private void JoinPage(UIWindow? window)
		{
			if (window is null)
			{
				if (ParentViewController is null) return;

				WillMoveToParentViewController(null);
				RemoveFromParentViewController();

				return;
			}

			UIResponder? page = View!.Superview;

			while (page is not (null or UIViewController)) page = page.NextResponder;

			if (page is not UIViewController parent || ParentViewController == parent) return;

			parent.AddChildViewController(this);
			DidMoveToParentViewController(parent);
		}

		/// <summary>Only a view hears when it comes into a window and leaves it.</summary>
		private sealed class Scout(Controller2 owner) : UIView
		{
			private readonly WeakReference<Controller2> _owner = new(owner);

			public override void MovedToWindow()
			{
				base.MovedToWindow();
				if (_owner.TryGetTarget(out Controller2? list)) list.JoinPage(Window);
			}
		}
	}

	/// <summary>The list tells its delegate of every new offset and inset; its controller's layout methods see neither (UIKit wraps the list in a view of its own).</summary>
	private sealed class Delegator2(UICollectionViewLayout layout, Controller2 controller) :
		ReorderableItemsViewDelegator2<ReorderableItemsView, ReorderableItemsViewController2<ReorderableItemsView>>(layout, controller)
	{
		private nfloat _top;

		public override void Scrolled(UIScrollView scrollView)
		{
			base.Scrolled(scrollView);
			KeepTop(scrollView);
		}

		public override void DidChangeAdjustedContentInset(UIScrollView scrollView)
		{
			FollowTop(scrollView, ref _top);
			KeepTop(scrollView);
		}
	}
}

/// <summary>A page that scrolls without a list stays at its top through a turn as well.</summary>
internal sealed class ScrollHandler : ScrollViewHandler
{
	protected override UIScrollView CreatePlatformView() => new Scroller();

	/// <summary>MAUI puts the offset of before back after every new size, also where the top has moved with it.</summary>
	public override void PlatformArrange(Rect rect)
	{
		UIScrollView view = PlatformView;
		bool atTop = Math.Abs(view.ContentOffset.Y + view.AdjustedContentInset.Top) < 0.5;

		base.PlatformArrange(rect);

		if (atTop && Math.Abs(view.ContentOffset.Y + view.AdjustedContentInset.Top) > 0.5)
		{
			view.ContentOffset = new CoreGraphics.CGPoint(view.ContentOffset.X, -view.AdjustedContentInset.Top);
		}
	}

	private sealed class Scroller : MauiScrollView
	{
		private nfloat _top;

		public override void AdjustedContentInsetDidChange()
		{
			base.AdjustedContentInsetDidChange();
			ListHandler.FollowTop(this, ref _top);
		}
	}
}
