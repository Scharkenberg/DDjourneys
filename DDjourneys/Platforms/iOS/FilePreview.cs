using Foundation;
using QuickLook;
using UIKit;

namespace DDjourneys.Platforms.iOS;

/// <summary>The system's preview of one file (zoom, print, share), over the page in front.</summary>
[Register("DDFilePreview")]
internal sealed class FilePreview : QLPreviewController, IQLPreviewControllerDataSource
{
	private readonly Item _item;

	private FilePreview(string path, string title)
	{
		_item = new Item(NSUrl.FromFilename(path), title);
		DataSource = this;
	}

	public static Task ShowAsync(string path, string title)
	{
		UIViewController front = Platform.GetCurrentUIViewController() ?? throw new InvalidOperationException("No page to show the file on.");

		return front.PresentViewControllerAsync(new FilePreview(path, title), true);
	}

	public nint PreviewItemCount(QLPreviewController controller) => 1;

	public IQLPreviewItem GetPreviewItem(QLPreviewController controller, nint index) => _item;

	private sealed class Item(NSUrl url, string title) : QLPreviewItem
	{
		public override NSUrl? PreviewItemUrl => url;

		public override string? PreviewItemTitle => title;
	}
}
