using DDjourneys.Core.Diagnostics;
using DDjourneys.Localization;
using DDjourneys.Support;

namespace DDjourneys.Controls;

/// <summary>
/// Shows the HTML of a notice (a disruption, a network message) in a <see cref="HybridWebView"/>. The page
/// (Resources/Raw/wwwroot/notice.html) rebuilds the markup through a whitelist, so only text, lists, tables,
/// links and pictures remain, in the colours of the app theme. A tap on a link is not followed: it is reported
/// through <see cref="LinkTapped"/> so the app decides what to do with it (see <see cref="NoticeLinks"/>); a tap
/// on a picture opens the page's own image viewer.
/// </summary>
public sealed partial class NoticeView : ContentView, IWebOwner
{
	public static readonly BindableProperty HtmlProperty = BindableProperty.Create(nameof(Html),
		typeof(string), typeof(NoticeView), string.Empty,
		propertyChanged: (view, _, _) => _ = ((NoticeView)view).PushHtmlAsync());

	private readonly HybridWebView _web;
	private bool _ready;
	private bool _subscribed;

	public NoticeView()
	{
		_web =
			new HybridWebView
			{
				DefaultFile = "notice.html",
				HorizontalOptions = LayoutOptions.Fill,
				VerticalOptions = LayoutOptions.Fill
			};

		_web.RawMessageReceived += OnRawMessage;
		_web.HandlerChanged +=
			(_, _) =>
			{
				WebBridge.PaintBackground(_web);
#if ANDROID
				if (_web.Handler?.PlatformView is Android.Webkit.WebView platformView)
				{
					// The page takes the text size with the theme, the app's own included.
					platformView.Settings.TextZoom = 100;
					DDjourneys.Platforms.Android.WebViewDiagnostics.Attach(platformView, "notice", () => _ready);
				}
#endif
			};
		WebBridge.PaintBackground(_web);

		Content = _web;

		HandlerChanged += OnHandlerChanged;
	}

	/// <summary>The notice as HTML (or plain text wrapped in paragraphs).</summary>
	public string Html { get => (string)GetValue(HtmlProperty); set => SetValue(HtmlProperty, value); }

	/// <summary>What stands above the text and scrolls with it, as JSON (title, facts, lines); set before <see cref="Html"/>.</summary>
	public string? Head { get; set; }

	/// <summary>A link of the notice was tapped (absolute address; http, https, mailto or tel).</summary>
	public event EventHandler<Uri>? LinkTapped;

	/// <summary>Shows a picture in the page's viewer (zoomable, closes with the button).</summary>
	public Task ShowImageAsync(Uri uri)
	{
		return CallAsync("image", WebBridge.Json(writer => writer.WriteString("url", uri.AbsoluteUri)));
	}

	/// <summary>The system ended the page: the web view starts anew; "ready" sends everything again.</summary>
	void IWebOwner.RestartWeb()
	{
		_ready = false;
		Content = null;
		WebBridge.Release(_web);
		Content = _web;
	}

	private void OnHandlerChanged(object? sender, EventArgs e)
	{
		if (Handler is null)
		{
			// The page is gone: release the native web view at once instead of waiting for its finaliser. Should the
			// view ever be attached again it gets a new handler and the page loads from the start.
			if (_web.Handler is not null)
			{
				WebBridge.Release(_web);
				_ready = false;
			}
		}

		WebBridge.Follow(OnThemeChanged, ref _subscribed, Handler is not null);
	}

	private async void OnThemeChanged(object? sender, EventArgs e)
	{
		WebBridge.PaintBackground(_web);

		if (_ready)
		{
			await CallAsync("theme", WebBridge.CurrentTheme().ToJson());
		}
	}

	private async void OnRawMessage(object? sender, HybridWebViewRawMessageReceivedEventArgs e)
	{
		string message = e.Message ?? string.Empty;

		try
		{
			if (message == "ready")
			{
				_ready = true;

				await PushInitAsync();
			}
			else if (message.StartsWith("link:", StringComparison.Ordinal)
				&& Uri.TryCreate(message[5..], UriKind.Absolute, out Uri? uri)
				&& uri.Scheme is "http" or "https" or "mailto" or "tel")
			{
				LinkTapped?.Invoke(this, uri);
			}
			else if (message.StartsWith("error:", StringComparison.Ordinal))
			{
				DiagnosticLog.Write($"[Notice JS] {message[6..]}");
			}
		}
		catch (Exception ex) { DiagnosticLog.Write($"[Notice] message '{message}' failed: {ex.Message}"); }
	}

	private Task PushInitAsync()
	{
		ExtrasStrings strings = LocalizationService.Current.CurrentStrings.Extras;

		string json =
			WebBridge.Json(
				writer =>
				{
					writer.WritePropertyName("theme");
					writer.WriteRawValue(WebBridge.CurrentTheme().ToJson());
					WriteText(writer);
					writer.WritePropertyName("labels");
					writer.WriteStartObject();
					writer.WriteString("close", strings.NoticeClose);
					writer.WriteString("imageFailed", strings.NoticeImageFailed);
					writer.WriteString("empty", strings.NoticeEmpty);
					writer.WriteEndObject();
				});

		return CallAsync("init", json);
	}

	private void WriteText(System.Text.Json.Utf8JsonWriter writer)
	{
		writer.WriteString("html", Html);

		if (Head is null) return;

		writer.WritePropertyName("head");
		writer.WriteRawValue(Head);
	}

	private Task PushHtmlAsync() =>
		_ready
			? CallAsync("html", WebBridge.Json(WriteText))
			: Task.CompletedTask;

	private Task CallAsync(string command, string json) =>
		WebBridge.CallAsync(_web, "ddNoticeCall", command, json, "Notice");
}
