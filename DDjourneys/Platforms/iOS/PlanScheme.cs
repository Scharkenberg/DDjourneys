using System.Globalization;
using DDjourneys.Core.Diagnostics;
using Foundation;
using WebKit;

namespace DDjourneys.Platforms.iOS;

/// <summary>
/// Answers the tile requests of the plan page under a scheme of its own (<c>ddplan://plan/_plan/...</c>). MAUI's handler of
/// the page's origin takes no notice of a request the web view has called off (every fast zoom does) and answers it
/// later, which WebKit punishes with an exception that ends the app; this one forgets such requests.
/// </summary>
/// <param name="open">The PNG or JPEG behind an address and its content type; null = not ours (404).</param>
internal sealed class PlanScheme(Func<Uri, (string ContentType, Task<Stream?> Answer)?> open) : NSObject, IWKUrlSchemeHandler
{
	public const string Name = "ddplan";

	// Only touched on the main thread, where WebKit starts and stops tasks.
	private readonly HashSet<IntPtr> _running = [];

	[Export("webView:startURLSchemeTask:")]
	public async void StartUrlSchemeTask(WKWebView webView, IWKUrlSchemeTask urlSchemeTask)
	{
		IntPtr id = urlSchemeTask.Handle;

		_running.Add(id);

		try
		{
			NSUrl url = urlSchemeTask.Request.Url!;
			NSData? body = null;
			string type = "text/plain";
			int status = 404;

			if (open(new Uri(url.AbsoluteString!)) is { } answer)
			{
				(type, status) = (answer.ContentType, 200);

				// Back on the main thread after the wait. An empty answer is a tile that failed: the page asks again.
				await using Stream? stream = await answer.Answer;

				if (stream is not null) body = NSData.FromStream(stream);
			}

			if (!_running.Remove(id)) return;

			using var headers = new NSMutableDictionary<NSString, NSString>();
			headers[(NSString)"Content-Type"] = (NSString)type;
			headers[(NSString)"Content-Length"] = (NSString)(body?.Length ?? 0).ToString(CultureInfo.InvariantCulture);
			headers[(NSString)"Cache-Control"] = (NSString)"no-store";

			using var response = new NSHttpUrlResponse(url, status, "HTTP/1.1", headers);

			urlSchemeTask.DidReceiveResponse(response);

			if (body is { Length: > 0 }) urlSchemeTask.DidReceiveData(body);

			urlSchemeTask.DidFinish();
		}
		catch (Exception ex)
		{
			DiagnosticLog.Write($"[Plan] answering the web view failed: {ex.Message}");

			// Without an answer the page would wait for this tile for good.
			if (_running.Remove(id)) urlSchemeTask.DidFailWithError(new NSError(NSError.NSUrlErrorDomain, (nint)(long)NSUrlError.CannotLoadFromNetwork));
		}
	}

	[Export("webView:stopURLSchemeTask:")]
	public void StopUrlSchemeTask(WKWebView webView, IWKUrlSchemeTask urlSchemeTask) => _running.Remove(urlSchemeTask.Handle);
}
