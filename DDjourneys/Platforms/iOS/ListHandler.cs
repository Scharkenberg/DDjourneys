using DDjourneys.Core.Diagnostics;
using Microsoft.Maui.Controls.Handlers.Items2;
using Microsoft.Maui.Handlers;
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

	private static void KeepTop(UIScrollView? list)
	{
		if (list is null || list.ContentOffset.Y != 0 || list.AdjustedContentInset.Top <= 0) return;
		if (list.Tracking || list.Dragging || list.Decelerating) return;

		DiagnosticLog.Write($"[UI] list back to its top, {(double)list.AdjustedContentInset.Top:F0} above offset 0");
		list.ContentOffset = new CoreGraphics.CGPoint(list.ContentOffset.X, -list.AdjustedContentInset.Top);
	}

	/// <summary>Every change of the offset or the insets lays the list out: seen here before it is drawn.</summary>
	private sealed class Controller2(ReorderableItemsView view, UICollectionViewLayout layout) : ReorderableItemsViewController2<ReorderableItemsView>(view, layout)
	{
		public override void ViewDidLayoutSubviews()
		{
			base.ViewDidLayoutSubviews();
			KeepTop(CollectionView);
		}
	}
}
