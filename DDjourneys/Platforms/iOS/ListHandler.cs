using DDjourneys.Core.Diagnostics;
using Microsoft.Maui.Controls.Handlers.Items2;
using Microsoft.Maui.Handlers;
using UIKit;

namespace DDjourneys.Platforms.iOS;

/// <summary>
/// MAUI puts a list back to offset 0 when its layout (another spacing) or its source is replaced, and what is no higher
/// than its view after a refresh. That is the top only without insets: ours start below the header
/// (<see cref="HeaderInset"/>), and the first card stood hidden under it.
/// </summary>
internal sealed class ListHandler : CollectionViewHandler2
{
	public ListHandler() : base(Mapper) { }

	public static void Install()
	{
		Mapper.AppendToMapping(nameof(ItemsView.ItemsSource), (handler, _) => KeepTop((handler as ListHandler)?.Controller?.CollectionView));
		RefreshViewHandler.Mapper.AppendToMapping(nameof(IRefreshView.IsRefreshing), (handler, view) =>
		{
			if (!view.IsRefreshing) KeepTop(handler.PlatformView.RefreshControl.Superview as UIScrollView);
		});
	}

	protected override void UpdateLayout()
	{
		base.UpdateLayout();
		KeepTop(Controller?.CollectionView);
	}

	private static void KeepTop(UIScrollView? list)
	{
		if (list is null || list.Dragging || list.ContentOffset.Y != 0 || list.AdjustedContentInset.Top <= 0) return;

		DiagnosticLog.Write($"[UI] list back to its top, {(double)list.AdjustedContentInset.Top:F0} below offset 0");
		list.ContentOffset = new CoreGraphics.CGPoint(list.ContentOffset.X, -list.AdjustedContentInset.Top);
	}
}
