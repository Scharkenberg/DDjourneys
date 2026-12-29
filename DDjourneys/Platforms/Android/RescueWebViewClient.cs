using System.Runtime.Versioning;
using DDjourneys.Controls;
using DDjourneys.Core.Diagnostics;
using Microsoft.Maui.Handlers;
using Microsoft.Maui.Platform;
using AWebView = global::Android.Webkit.WebView;
using RenderProcessGoneDetail = global::Android.Webkit.RenderProcessGoneDetail;

namespace DDjourneys.Platforms.Android;

/// <summary>
/// The system may end a web page's process (memory). Unanswered, it ends the app too; here the page starts anew instead,
/// or stays empty when it was ended twice within seconds.
/// </summary>
internal sealed class RescueWebViewClient(HybridWebViewHandler handler) : MauiHybridWebViewClient(handler)
{
	private static long _last = -60_000;

	private readonly WeakReference<HybridWebViewHandler> _owner = new(handler);

	[SupportedOSPlatform("android26.0")]
	public override bool OnRenderProcessGone(AWebView? view, RenderProcessGoneDetail? detail)
	{
		long now = Environment.TickCount64;
		bool again = now - Interlocked.Exchange(ref _last, now) < 10_000;

		DiagnosticLog.Write($"[Web] page ended by the system (crashed: {detail?.DidCrash()}){(again ? ", twice in a row: left empty" : string.Empty)}");

		if (!again)
		{
			MainThread.BeginInvokeOnMainThread(
				() =>
				{
					Element? element = _owner.TryGetTarget(out HybridWebViewHandler? gone) ? gone.VirtualView as Element : null;

					while (element is not (null or IWebOwner)) element = element.Parent;

					(element as IWebOwner)?.RestartWeb();
				});
		}

		return true;
	}
}
