using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using DDjourneys.Core.Diagnostics;
using DDjourneys.Core.Mapping;
using Microsoft.Maui.Platform;

namespace DDjourneys.Support;

/// <summary>
/// What the app's two web pages (the map and the notice viewer, both in a <see cref="HybridWebView"/>) share:
/// calling a page function with string arguments and the active theme as the pages need it.
/// </summary>
public static class WebBridge
{
	// Metadata for a plain string, built by hand (a one-liner; no context type needed for it).
	internal static readonly JsonTypeInfo<string> StringInfo =
		JsonMetadataServices.CreateValueInfo<string>(
			new JsonSerializerOptions { TypeInfoResolver = JsonTypeInfoResolver.Combine() },
			JsonMetadataServices.StringConverter);

	/// <summary>One JSON object for a page call, written by <paramref name="body"/> between its braces.</summary>
	public static string Json(Action<Utf8JsonWriter> body)
	{
		var buffer = new System.Buffers.ArrayBufferWriter<byte>();

		using (var writer = new Utf8JsonWriter(buffer))
		{
			writer.WriteStartObject();
			body(writer);
			writer.WriteEndObject();
		}

		return System.Text.Encoding.UTF8.GetString(buffer.WrittenSpan);
	}

	/// <summary>Calls <c>function(command, json)</c> in the page; failures are logged, never thrown (false).</summary>
	public static async Task<bool> CallAsync(HybridWebView web, string function, string command, string? json, string log)
	{
		try
		{
			await MainThread.InvokeOnMainThreadAsync(
				() => web.InvokeJavaScriptAsync<string>(function, StringInfo, [command, json],
					[StringInfo, StringInfo]));

			return true;
		}
		catch (Exception ex)
		{
			DiagnosticLog.Write($"[{log}] '{command}' failed: {ex.Message}");

			return false;
		}
	}

	/// <summary>The form with an argument between the command and the json (the map's layer command: id and payload).</summary>
	public static async Task CallAsync(HybridWebView web, string function, string command, string argument,
		string? json, string log)
	{
		try
		{
			await MainThread.InvokeOnMainThreadAsync(
				() => web.InvokeJavaScriptAsync<string>(function, StringInfo, [command, argument, json],
					[StringInfo, StringInfo, StringInfo]));
		}
		catch (Exception ex) { DiagnosticLog.Write($"[{log}] '{command}' failed: {ex.Message}"); }
	}

	/// <summary>The app's name at the end of the web view's own User-Agent: map services ask to be told who loads from them.</summary>
	public static void NameApp(HybridWebView web)
	{
#if IOS
		web.WebViewInitializing += (_, e) => e.PlatformArgs?.Configuration.ApplicationNameForUserAgent = DDjourneys.Core.Api.ApiClient.UserAgent;
#elif ANDROID
		web.WebViewInitialized += (_, e) => e.PlatformArgs?.Settings.UserAgentString += " " + DDjourneys.Core.Api.ApiClient.UserAgent;
#elif WINDOWS
		web.WebViewInitialized += (_, e) => e.PlatformArgs?.Settings.UserAgent += " " + DDjourneys.Core.Api.ApiClient.UserAgent;
#endif
	}

	/// <summary>
	/// Paints the frame of the web view in the theme background, on the control and on the native web view, so the
	/// page never shows its own white (or the previous theme) before or around its content.
	/// </summary>
	public static void PaintBackground(HybridWebView web)
	{
		try
		{
			Color background = Theme.ColorOf("Bg", Colors.White);

			web.BackgroundColor = background;

#if ANDROID
			if (web.Handler?.PlatformView is Android.Webkit.WebView native)
			{
				native.SetBackgroundColor(background.ToPlatform());
			}
#elif WINDOWS
			if (web.Handler?.PlatformView is Microsoft.UI.Xaml.Controls.WebView2 native)
			{
				native.DefaultBackgroundColor = background.ToWindowsColor();
			}
#elif IOS
			if (web.Handler?.PlatformView is WebKit.WKWebView native)
			{
				UIKit.UIColor color = background.ToPlatform();

				native.Opaque = false;
				native.BackgroundColor = color;
				native.UnderPageBackgroundColor = color;
				native.ScrollView.BackgroundColor = color;

				// The page fills the view and scrolls nothing of its own: no rubber band, no inset for the system bars.
				native.ScrollView.Bounces = false;
				native.ScrollView.ContentInsetAdjustmentBehavior = UIKit.UIScrollViewContentInsetAdjustmentBehavior.Never;
			}
#endif
		}
		catch (Exception ex) { DiagnosticLog.Write($"[Web] background not painted: {ex.Message}"); }
	}

	/// <summary>Follows everything <see cref="CurrentTheme"/> tells the pages while <paramref name="on"/> (see <see cref="Theme.Follow"/>).</summary>
	public static void Follow(EventHandler handler, ref bool following, bool on)
	{
		if (following == on) return;

		if (on)
		{
			SystemAccessibility.Changed += handler;
			Motion.Changed += handler;
		}
		else
		{
			SystemAccessibility.Changed -= handler;
			Motion.Changed -= handler;
		}

		Theme.Follow(handler, ref following, on);
	}

	/// <summary>What the pages take over from the app: the colours of the active theme, font and text size, and whether to animate.</summary>
	public static MapTheme CurrentTheme()
	{
		static string Hex(string key, string fallback)
		{
			Color color = Theme.ColorOf(key, Color.FromArgb(fallback));

			return $"#{(int)Math.Round(color.Red * 255):X2}{(int)Math.Round(color.Green * 255):X2}{(int)Math.Round(color.Blue * 255):X2}";
		}

		return
			Theme.IsDark
				? new MapTheme(
					true,
					Hex("Bg", "#0C1418"), Hex("Surface", "#16232A"), Hex("Raised", "#23343E"), Hex("Outline", "#456070"),
					Hex("Ink", "#E9EFF1"), Hex("InkMuted", "#A2B3BC"), Hex("Accent", "#5CC0DA"), Hex("AccentSoft", "#1B3E4A"),
					Hex("OnTime", "#4ADE80"),
					Theme.Font,
					SystemAccessibility.TextScale * Theme.TextFactor,
					Motion.Enabled)
				: new MapTheme(
					false,
					Hex("Bg", "#F2F4F5"), Hex("Surface", "#FFFFFF"), Hex("Raised", "#DFE6E9"), Hex("Outline", "#B4C1C7"),
					Hex("Ink", "#0F1A1F"), Hex("InkMuted", "#4A5960"), Hex("Accent", "#0B6E8A"), Hex("AccentSoft", "#D3E9F0"),
					Hex("OnTime", "#15803D"),
					Theme.Font,
					SystemAccessibility.TextScale * Theme.TextFactor,
					Motion.Enabled);
	}

	/// <summary>
	/// Lets the native web view of a page that is gone go. Windows: only once its requests are answered and a moment later,
	/// because MAUI's request handler (an async void) touches the web view after the answer and threw on a closed one,
	/// which ended the app (leaving the network map while its tiles were still being drawn). A view that is attached
	/// again meanwhile is kept.
	/// </summary>
	public static void Release(HybridWebView web, Func<bool>? busy = null)
	{
#if WINDOWS
		_ = ReleaseLaterAsync(web, busy);
#else
		web.Handler?.DisconnectHandler();
#endif
	}

#if WINDOWS
	private static async Task ReleaseLaterAsync(HybridWebView web, Func<bool>? busy)
	{
		try
		{
			for (int i = 0; i < 200 && busy?.Invoke() == true; i++) await Task.Delay(50);

			await Task.Delay(1000);

			if (web.Parent is VisualElement { Handler: not null }) return;

			web.Handler?.DisconnectHandler();
		}
		catch (Exception ex) { DiagnosticLog.Write($"[Web] releasing a web view failed: {ex.Message}"); }
	}
#endif
}
