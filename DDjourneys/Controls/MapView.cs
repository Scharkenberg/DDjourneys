using System.Text.Json;
using System.Text.Json.Nodes;
using DDjourneys.Core.Diagnostics;
using DDjourneys.Core.Mapping;
using DDjourneys.Core.Serialization;
using DDjourneys.Core.Services;
using DDjourneys.Localization;
using DDjourneys.Support;

namespace DDjourneys.Controls;

/// <summary>
/// A map. On Android the vector engine is the native map (MapLibre Native, <c>Platforms/Android/NativeMapView</c>);
/// everywhere else, and for the Leaflet engine, it is the map page (Resources/Raw/wwwroot/index.html) in a
/// <see cref="HybridWebView"/>. Both speak one protocol: C# sends <c>ddMapCall</c> commands with JSON, the map
/// answers with the page's raw messages ("ready", "view:", "tap:", "open:url", "error:text", "file:path" - the
/// page's ask for a file of the kept city map). The vector basemap is CARTO's with the user's key, else the key-less
/// OpenFreeMap style, without a network the city map kept on the device; recoloured from the active app theme. Give it a <see cref="MapScene"/>; it keeps the scene and
/// re-applies it when needed.
/// </summary>
public sealed partial class MapView : ContentView, IWebOwner
{
	/// <summary>Height of the free strip below the map (see the constructor).</summary>
	public const double StripHeight = 32;

	/// <summary>Preference key: whether the map re-fits itself to its scene ("Auto-fit").</summary>
	private const string AutoFitKey = "MapAutoFit";

	/// <summary>Preference key: the height the user dragged the map to with the grip chin.</summary>
	private const string HeightKey = "MapHeight";

	/// <summary>Height the map starts with when the grip chin can resize it (see <see cref="ResizableByGrip"/>).</summary>
	private const double DefaultHeight = 320;

	/// <summary>Height of the grip chin where it drags: a little taller than the plain strip, still slim.</summary>
	private const double GripHeight = 28;

	/// <summary>The grip chin never drags the map below this: the strip itself and a first look at the scene must fit.</summary>
	private const double MinHeight = 160;

	/// <summary>The share of the window the grip chin can grow the map to: part of the page always stays in reach.</summary>
	private const double WindowShare = 0.9;

	private HybridWebView _web;
	private MapEngine _engine;
	private bool _bootReceived;
	private bool _pageBlocked;
	private string _pageReason = string.Empty;
	private readonly Button _bypassButton;
	private readonly Button _leafletButton;
	private MapScene? _scene;
	private string? _pendingFocus;
	private bool _ready;
	private System.Diagnostics.Stopwatch _created = System.Diagnostics.Stopwatch.StartNew();
	private bool _pageReady;
	private bool _subscribed;
	private bool _followsTheme;
	private string _sentKey = string.Empty;
	private readonly Border _notice;
	private readonly Grid _grid;
	private readonly Button _settingsButton;
	private readonly Label _noticeText;
	private readonly Dictionary<string, MapScene> _layers = new(StringComparer.Ordinal);

#if ANDROID
	// The native map (vector engine on Android); null while the web view (Leaflet) or the notice is shown.
	private Platforms.Android.NativeMapView? _native;
	private bool _nativeDrawn;
#endif

	// The layer panel's rows, re-pushed when the page (re)boots: they arrive before the map is ready.
	private (string Title, IReadOnlyList<MapLayerRow> Rows)? _layerRows;
	private (bool Explore, bool Pick, double? Latitude, double? Longitude, int Zoom)? _mode;

	// The grip chin: the strip under the map, and the handle that drags its height (see ResizableByGrip).
	private readonly Border _chin;
	private bool _resizableByGrip;
	private bool _draggingHeight;
	private double _pressHeight;

	public MapView()
	{
		_web = CreateWeb();

		// The web view takes every touch (a swipe pans the map), so a strip of plain page background stays below
		// it, inside the view's own bounds: there is always somewhere to put a finger to scroll the page or
		// to go back, on any screen size. Where the map has a frame of its own (ResizableByGrip), the strip is
		// the grip chin as well: the handle that drags the map's height.
		var strip =
			new Border
			{
				HeightRequest = StripHeight,
				BackgroundColor = Colors.Transparent,
				StrokeThickness = 0,
				Content =
					new BoxView
					{
						WidthRequest = 40,
						HeightRequest = 4,
						CornerRadius = 2,
						HorizontalOptions = LayoutOptions.Center,
						VerticalOptions = LayoutOptions.Center,
						Opacity = 0.6
					}
			};

		((BoxView)strip.Content).SetDynamicResource(BoxView.ColorProperty, "Outline");

		_chin = strip;
		_chin.HandlerChanged += OnChinHandlerChanged;

		// Shown instead of the map on a device that cannot draw it: one calm card, no error styling.
		_noticeText = new Label { HorizontalTextAlignment = TextAlignment.Center };

		_noticeText.SetDynamicResource(Label.TextColorProperty, "InkMuted");

		_settingsButton =
			new Button
			{
				HorizontalOptions = LayoutOptions.Center,
				StyleClass = ["Tonal"]
			};

		_settingsButton.Clicked += async (_, _) => await TabRoots.OpenAsync(Routes.Settings);

		_bypassButton =
			new Button
			{
				HorizontalOptions = LayoutOptions.Center,
				StyleClass = ["Tonal"]
			};

		_bypassButton.Clicked += async (_, _) => await BypassAsync();

		_leafletButton =
			new Button
			{
				HorizontalOptions = LayoutOptions.Center,
				StyleClass = ["Tonal"]
			};

		_leafletButton.Clicked += (_, _) => MapAvailability.SetEngine(MapEngine.Leaflet);

		_notice =
			new Border
			{
				IsVisible = false,
				StrokeThickness = 0,
				Padding = new Thickness(24),
				Content =
					new VerticalStackLayout
					{
						Spacing = 14,
						VerticalOptions = LayoutOptions.Center,
						Children =
						{
							new Icon
							{
								Glyph = IconGlyph.Map,
								Size = 36,
								HorizontalOptions = LayoutOptions.Center
							},
							_noticeText,
							_leafletButton,
							_bypassButton,
							_settingsButton
						}
					}
			};

		_notice.SetDynamicResource(Border.BackgroundColorProperty, "Bg");

		// The web view joins the grid only when the device can draw the map (see ApplyAvailability):
		// a web view that is not in the tree never loads its page.
		_grid =
			new Grid
			{
				RowDefinitions =
				[
					new RowDefinition(GridLength.Star),
					new RowDefinition(GridLength.Auto)],
				RowSpacing = 0,
				Children =
				{
					_notice,
					strip
				}
			};

		Content = _grid;

		Grid.SetRow(strip, 1);

		ApplyAvailability();

		HandlerChanged += OnHandlerChanged;
	}

	/// <summary>A fresh web view: each (re)start of the page gets its own, so no state of an earlier engine is left in it.</summary>
	private HybridWebView CreateWeb()
	{
		var web =
			new HybridWebView
			{
				HorizontalOptions = LayoutOptions.Fill,
				VerticalOptions = LayoutOptions.Fill
			};

		web.RawMessageReceived += OnRawMessage;
		WebBridge.NameApp(web);

		// Logging on: every request the page makes, so a style, a tile or a script that never arrives shows.
		if (DiagnosticLog.Enabled)
		{
			web.WebResourceRequested += (_, e) => DiagnosticLog.Write($"[Map] page requests {e.Uri}");
		}

		_created = System.Diagnostics.Stopwatch.StartNew();
		DiagnosticLog.Write("[Map] web view created");

#if ANDROID
		// The page scales its own text by the OS text size (see MapTheme.FontScale); the web view must not
		// scale it a second time.
		web.HandlerChanged +=
			(_, _) =>
			{
				WebBridge.PaintBackground(web);

				if (web.Handler?.PlatformView is Android.Webkit.WebView platformView)
				{
					platformView.Settings.TextZoom = 100;

					// Logging on: what the device and its web view are, and a look inside the page when it stays silent.
					DDjourneys.Platforms.Android.WebViewDiagnostics.Attach(platformView, "map", () => _pageReady);
				}
			};
#elif IOS
		web.HandlerChanged += (_, _) => WebBridge.PaintBackground(web);
#endif

		return web;
	}

	/// <summary>Shows the scene (replacing the previous one). Markers with the same id stay in place.</summary>
	public Task ShowAsync(MapScene scene)
	{
		_scene = scene;

		return PushSceneAsync();
	}

	/// <summary>The visible area changed (after a pan or zoom, debounced by the page).</summary>
	public event EventHandler<MapViewport>? ViewportChanged;

	/// <summary>A marker of a layer (see <see cref="SetLayerAsync"/>) was tapped: its id.</summary>
	public event EventHandler<string>? MarkerTapped;

	/// <summary>The layer panel or a marker's popup is open (true) or closed again: nothing else belongs over the map then.</summary>
	public event EventHandler<bool>? CoveredChanged;

	/// <summary>The bare map was tapped (no marker): the point.</summary>
	public event EventHandler<(double Latitude, double Longitude)>? PointTapped;

	/// <summary>A row of the map's layer switch panel; a link row announces its tap instead of toggling.</summary>
	public sealed record MapLayerRow(string Id, string Label, bool Checked, bool Link = false);

	/// <summary>The rows of the map's layer panel were used: their ids and states (false clears a layer).</summary>
	public event EventHandler<IReadOnlyDictionary<string, bool>>? LayersChanged;

	/// <summary>
	/// One layer of the map: markers on top of the scene (stops in the viewport, later live vehicles), filled
	/// areas (tariff zones) and lines - sent once per change, never on every viewport change. Layer ids are
	/// marker-id namespaces ("stops", "parking", "bikes", "vehicles"). An empty scene clears the
	/// layer. Markers of a layer are tappable: a tap raises <see cref="MarkerTapped"/> instead of a popup.
	/// </summary>
	public Task SetLayerAsync(string id, MapScene layer)
	{
		_layers[id] = layer;

		return PushLayerAsync(id);
	}

	/// <summary>
	/// The rows of the map's layer panel (the labels are localised here, the page owns no strings). Without
	/// rows the panel disappears; a link row (no checkbox) posts its id on tap for the host page to act on.
	/// </summary>
	public Task SetLayersAsync(string title, IReadOnlyList<MapLayerRow> rows)
	{
		_layerRows = (title, rows);

		// Sent once the page is ready (the ready step sends the last rows).
		if (!_ready) return Task.CompletedTask;

		// A node tree, not a reflected dictionary: the app serialises by source-generated metadata only.
		var state = new JsonObject();

		foreach (MapLayerRow row in rows.Where(row => !row.Link))
		{
			state[row.Id] = row.Checked;
		}

		string json =
			new JsonObject
			{
				["label"] = title,
				["rows"] =
					Wire.Array(
						rows.Select(
							row => (JsonNode?)new JsonObject
							{
								["id"] = row.Id,
								["label"] = row.Label,
								["link"] = row.Link
							})),
				["state"] = state
			}.ToJsonString();

		return CallAsync("layers", json);
	}

	/// <summary>
	/// Explore mode follows the viewport (no auto-fit); pick mode asks for a point.
	/// A centre moves the view there at once.
	/// </summary>
	public async Task SetModeAsync(bool explore, bool pick, double? latitude = null, double? longitude = null, int zoom = 15)
	{
		_mode = (explore, pick, latitude, longitude, zoom);

		await PushModeAsync();
	}

	/// <summary>Centres the marker with this id, close enough to see its surroundings; a marker of the scene opens its popup.</summary>
	public async Task FocusAsync(string markerId)
	{
		if (!_ready)
		{
			_pendingFocus = markerId;

			return;
		}

		await CallAsync("focus", System.Text.Json.JsonSerializer.Serialize(markerId, WebBridge.StringInfo));
	}

	/// <summary>
	/// The grip chin (the strip under the map) drags the map's height: from <see cref="MinHeight"/> up to most of
	/// the window, starting at <see cref="DefaultHeight"/>; the height the user chose is kept in the preferences.
	/// The page-filling map leaves this off: there the chin keeps its one role, the strip that scrolls the page.
	/// </summary>
	public bool ResizableByGrip
	{
		get => _resizableByGrip;
		set
		{
			_resizableByGrip = value;

			if (value)
			{
				FitHeight();
				Loaded += (_, _) =>
				{
					FollowWindow(Window);
					FitHeight();
				};
				Unloaded += (_, _) => FollowWindow(null);

				// The handle is a thumb target, not a hairline: the strip is taller where it can be dragged.
				_chin.HeightRequest = GripHeight;

				SemanticProperties.SetDescription(_chin,
					LocalizationService.Current.CurrentStrings.Extras.MapGrip);
			}
		}
	}

	/// <summary>The chin's platform view arrived (or went): the height drag hangs on its native events.</summary>
	private void OnChinHandlerChanged(object? sender, EventArgs e)
	{
#if ANDROID
		if (_chin.Handler?.PlatformView is Android.Views.View view)
		{
			view.SetOnTouchListener(new ChinDragListener(this));
		}
#elif WINDOWS
		AttachChin(_chin.Handler?.PlatformView as Microsoft.UI.Xaml.UIElement);
#elif IOS
		AttachChin(_chin.Handler?.PlatformView as UIKit.UIView);
#endif
	}

	/// <summary>The chin drag began: the height the map had when the finger came down.</summary>
	private void BeginHeightDrag()
	{
		_draggingHeight = true;
		_pressHeight = HeightRequest >= MinHeight ? HeightRequest : Height;

		// The handle answers the touch: it lights up while it is held.
		if (_chin.Content is BoxView bar)
		{
			bar.Opacity = 1;
			bar.WidthRequest = 56;
		}
	}

	/// <summary>The chin moved this far down since the drag began (negative: up).</summary>
	private void MoveHeightDrag(double distance)
	{
		if (!_draggingHeight) return;

		HeightRequest = Math.Clamp(_pressHeight + distance, MinHeight, HeightCeiling());
	}

	/// <summary>The chin drag ended: the height the user chose stays for the next time.</summary>
	private void EndHeightDrag()
	{
		if (!_draggingHeight) return;

		_draggingHeight = false;

		if (_chin.Content is BoxView bar)
		{
			bar.Opacity = 0.6;
			bar.WidthRequest = 40;
		}

		Preferences.Default.Set(HeightKey, HeightRequest);
	}

	/// <summary>The largest height the chin may drag the map to: most of the window, so part of the page stays in reach.</summary>
	private double HeightCeiling() =>
		Math.Max(MinHeight, WindowShare * (Window is { Height: > 0 } window ? window.Height : DefaultHeight));

	private Window? _window;

	private void FollowWindow(Window? window)
	{
		_window?.SizeChanged -= OnWindowSizeChanged;
		_window = window;
		_window?.SizeChanged += OnWindowSizeChanged;
	}

	private void OnWindowSizeChanged(object? sender, EventArgs e) => FitHeight();

	/// <summary>The height the user chose, as far as the window has room for it: what is stored stays as chosen.</summary>
	private void FitHeight()
	{
		if (_draggingHeight) return;

		double wanted = Preferences.Default.Get(HeightKey, DefaultHeight);

		HeightRequest = Window is null ? Math.Max(MinHeight, wanted) : Math.Clamp(wanted, MinHeight, HeightCeiling());
	}

	private void OnHandlerChanged(object? sender, EventArgs e)
	{
		WebBridge.Follow(OnThemeChanged, ref _followsTheme, Handler is not null);

		if (Handler is null)
		{
			// The page is gone: release the native web view at once instead of waiting for its finaliser. Should the
			// view ever be attached again it gets a new handler and the page boots from the start.
			if (_web.Handler is not null)
			{
				WebBridge.Release(_web);
				_pageReady = false;
				_ready = false;
				_bootReceived = false;
			}

#if ANDROID
			if (_native?.Handler is { } nativeHandler)
			{
				nativeHandler.DisconnectHandler();
				_pageReady = false;
				_ready = false;
			}
#endif

			if (_subscribed)
			{
				// Left in an orderly way: not a crash.
				MapSupport.Finish();

				MapAvailability.Changed -= OnAvailabilityChanged;
				LocalizationService.Current.PropertyChanged -= OnLanguageChanged;
				Connectivity.Current.ConnectivityChanged -= OnConnectivityChanged;
				_connectivity?.Cancel();
				_subscribed = false;
			}

			return;
		}

		if (!_subscribed)
		{
			MapAvailability.Changed += OnAvailabilityChanged;
			LocalizationService.Current.PropertyChanged += OnLanguageChanged;
			Connectivity.Current.ConnectivityChanged += OnConnectivityChanged;
			_subscribed = true;
		}
	}

	private void OnRawMessage(object? sender, HybridWebViewRawMessageReceivedEventArgs e)
	{
		// A web view that was replaced (another engine) may still say something.
		if (ReferenceEquals(sender, _web))
		{
			HandleMessage(e.Message ?? string.Empty);
		}
	}

#if ANDROID
	private void OnNativeMessage(Platforms.Android.NativeMapView sender, string message)
	{
		// A native map that was replaced may still say something.
		if (!ReferenceEquals(sender, _native)) return;

		// The first frame the native map rendered: the device runs it, the start can no longer end the app.
		if (message == "drawn")
		{
			if (!_nativeDrawn)
			{
				_nativeDrawn = true;

				MapSupport.Finish();

				DiagnosticLog.Write($"[Map] native map drew its first frame {_created.ElapsedMilliseconds} ms after it was created");
			}

			return;
		}

		HandleMessage(message);
	}
#endif

	/// <summary>Whether the native map draws (the vector engine on Android).</summary>
	private bool IsNative
	{
		get
		{
#if ANDROID
			return _native is not null;
#else
			return false;
#endif
		}
	}

	/// <summary>A message of the map page or of the native map: the same protocol.</summary>
	private async void HandleMessage(string message)
	{
		try
		{
			if (message == "boot")
			{
				// The page is up (again, when the system had ended it) and waits for the engine: the choice is the app's.
				_bootReceived = true;
				_pageReady = false;
				_ready = false;

				await StartPageAsync(MapSupport.Bypassed);
			}
			else if (message == "ready")
			{
				_pageReady = true;

				// The page is loaded and its engine started; the native map only drew nothing yet (see OnNativeMessage).
				if (!IsNative)
				{
					MapSupport.Finish();
				}

				DiagnosticLog.Write($"[Map] {(IsNative ? "native map" : "page")} ready {_created.ElapsedMilliseconds} ms after it was created");

				// Scene, layers and mode are the UI thread's.
				await MainThread.InvokeOnMainThreadAsync(() =>
				{
					CoveredChanged?.Invoke(this, false);

					return InitializeAsync();
				});
			}
			else if (message.StartsWith("unsupported:", StringComparison.Ordinal))
			{
				// The page's own check (WebGL 2, language features) failed before MapLibre was loaded.
				_pageBlocked = true;
				_pageReason = message[12..];

				DiagnosticLog.Write($"[Map] the page cannot draw the map: {_pageReason}");

				MapSupport.Finish();

				await MainThread.InvokeOnMainThreadAsync(ApplyAvailability);
			}
			else if (message == "keyrejected")
			{
				// CARTO refused the key: the map already went on with the key-less style; Settings says why.
				MapAvailability.Reject();
			}
			else if (message.StartsWith("open:", StringComparison.Ordinal)
				&& Uri.TryCreate(message[5..], UriKind.Absolute, out Uri? uri)
				&& uri.Scheme is "http" or "https")
			{
				await Launcher.Default.OpenAsync(uri);
			}
			else if (message.StartsWith("view:", StringComparison.Ordinal))
			{
				RaiseViewport(message[5..]);
			}
			else if (message.StartsWith("tap:", StringComparison.Ordinal))
			{
				string id = message[4..];

				await MainThread.InvokeOnMainThreadAsync(() => MarkerTapped?.Invoke(this, id));
			}
			else if (message.StartsWith("point:", StringComparison.Ordinal)
				&& message[6..].Split(',') is [var lat, var lon]
				&& double.TryParse(lat, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double latitude)
				&& double.TryParse(lon, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double longitude))
			{
				await MainThread.InvokeOnMainThreadAsync(() => PointTapped?.Invoke(this, (latitude, longitude)));
			}
			else if (message.StartsWith("auto:", StringComparison.Ordinal))
			{
				Preferences.Default.Set(AutoFitKey, message == "auto:true");
			}
			else if (message.StartsWith("layers:", StringComparison.Ordinal))
			{
				// The layer panel was used: every row's state, so the page host stays stateless.
				TryRaiseLayersChanged(message[7..]);
			}
			else if (message.StartsWith("over:", StringComparison.Ordinal))
			{
				await MainThread.InvokeOnMainThreadAsync(() => CoveredChanged?.Invoke(this, message == "over:true"));
			}
			else if (message.StartsWith("error:", StringComparison.Ordinal))
			{
				DiagnosticLog.Write($"[Map JS] {message[6..]}");
			}
			else if (message.StartsWith("log:", StringComparison.Ordinal))
			{
				// The page's own diagnostics (engine, language features, WebGL, errors with stack, map events).
				DiagnosticLog.Write($"[Map page] {message[4..]}");
			}
			else if (message.StartsWith("file:", StringComparison.Ordinal))
			{
				byte[]? file = await CityTilesStore.ReadAsync(message[5..]);

				await CallAsync("file",
					new JsonObject { ["path"] = message[5..], ["data"] = file is null ? null : Convert.ToBase64String(file) }.ToJsonString());
			}
		}
		catch (Exception ex) { DiagnosticLog.Write($"[Map] message '{message}' failed: {ex.Message}"); }
	}

	private async Task InitializeAsync()
	{
		string key = MapAvailability.Key;

		DiagnosticLog.Write($"[Map] sending init ({_created.ElapsedMilliseconds} ms)");

		JsonObject init = JsonNode.Parse(WebBridge.CurrentTheme().ToInitJson(key, Preferences.Default.Get(AutoFitKey, true)))!.AsObject();

		// Diagnostics only while "Log to file" is on: otherwise the map says nothing it would not need to.
		init["log"] = DiagnosticLog.Enabled;

		init["labels"] = Labels();
		init["online"] = Online;
		init["offline"] = CityTilesStore.Folder;
		init["agent"] = DDjourneys.Core.Api.ApiClient.UserAgent;

		await CallAsync("init", init.ToJsonString());

		_ready = true;
		_sentKey = key;
		_drawnLines = null;

		DiagnosticLog.Write($"[Map] init answered ({_created.ElapsedMilliseconds} ms), pushing scene, mode and layers");

		await PushSceneAsync();
		await PushModeAsync();
		await PushLayersAsync();

		if (_layerRows is { } panel)
		{
			await SetLayersAsync(panel.Title, panel.Rows);
		}

		if (_pendingFocus is { } id)
		{
			_pendingFocus = null;

			await FocusAsync(id);
		}
	}

	private static JsonObject Labels()
	{
		ExtrasStrings strings = LocalizationService.Current.CurrentStrings.Extras;

		return new JsonObject
		{
			["autoFit"] = strings.MapAutoFit,
			["fitNow"] = strings.MapFitNow,
			["info"] = strings.MapInfo,
			["offlineTile"] = strings.MapOfflineTiles,
			["zoomIn"] = strings.NetworkMapZoomIn,
			["zoomOut"] = strings.NetworkMapZoomOut
		};
	}

	private async void OnLanguageChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
	{
		ApplyAvailability();

		if (_ready) await CallAsync("labels", Labels().ToJsonString());
	}

	private static bool Online => Connectivity.Current.NetworkAccess != NetworkAccess.None;

	private CancellationTokenSource? _connectivity;

	/// <summary>The network went or came back: told once it has settled (a phone changing cells flickers).</summary>
	private async void OnConnectivityChanged(object? sender, ConnectivityChangedEventArgs e)
	{
		_connectivity?.Cancel();
		_connectivity = new CancellationTokenSource();

		if (!await Quietly.DelayAsync(TimeSpan.FromSeconds(3), _connectivity.Token) || !_ready) return;

		await CallAsync("online", new JsonObject { ["online"] = Online, ["offline"] = CityTilesStore.Folder }.ToJsonString());
	}

	private void OnAvailabilityChanged(object? sender, EventArgs e) =>
		MainThread.BeginInvokeOnMainThread(
			async () =>
			{
				string key = MapAvailability.Key;
				bool keyChanged = !string.Equals(key, _sentKey, StringComparison.Ordinal);

				ApplyAvailability();

				if (!_pageReady || !_ready || !keyChanged) return;

				// A different key: the map draws the basemap again with it (or without one: the key-less style).
				_sentKey = key;

				await CallAsync("key",
					$"{{\"key\":{System.Text.Json.JsonSerializer.Serialize(key, WebBridge.StringInfo)}}}");
			});

	/// <summary>Tells the page which engine to start (and whether to ignore its own checks).</summary>
	private Task StartPageAsync(bool force) =>
		WebBridge.CallAsync(
			_web,
			"ddBoot",
			"start",
			$"{{\"engine\":\"{(_engine == MapEngine.Leaflet ? MapAvailability.LeafletId : MapAvailability.CartoId)}\",\"force\":{(force ? "true" : "false")},\"log\":{(DiagnosticLog.Enabled ? "true" : "false")}}}",
			"Map");

	/// <summary>"Try anyway": the checks stop applying; the page that is already loaded is told to go on, else the web view is created now.</summary>
	private async Task BypassAsync()
	{
		MapSupport.Bypass();

		_pageBlocked = false;

		bool attached = _grid.Children.Contains(_web);

		ApplyAvailability();

		// A native map is created by ApplyAvailability itself; a page that is already loaded is told to go on.
		if (attached && _bootReceived && !IsNative)
		{
			await StartPageAsync(true);
		}
	}

	/// <summary>
	/// The map when it can be drawn, else the notice that says why and what can be done. The vector engine is the
	/// native map on Android (a key is optional: without one the key-less style is drawn) and the map page elsewhere;
	/// the Leaflet engine is always the page. The device check and the crash marker only guard the vector engine.
	/// A change of engine starts a new map.
	/// </summary>
	private void ApplyAvailability()
	{
		MapEngine engine = MapAvailability.Engine;
		bool vector = engine == MapEngine.Carto;
		MapBlock block = vector ? MapSupport.Block : MapBlock.None;
		bool wanted = block == MapBlock.None;
#if ANDROID
		bool native = vector;
#else
		bool native = false;
#endif
		bool attached = _grid.Children.Contains(_web);

		if (attached && (!wanted || native || engine != _engine))
		{
			DropWeb(wanted ? "engine changed" : "map not wanted");

			attached = false;
		}

#if ANDROID
		if (_native is { } current && (!wanted || !native))
		{
			DiagnosticLog.Write($"[Map] native map removed ({(wanted ? "engine changed" : "map not wanted")})");

			_grid.Children.Remove(current);
			current.MessageReceived -= OnNativeMessage;
			MapSupport.Finish();
			current.Handler?.DisconnectHandler();

			_native = null;
			_pageReady = false;
			_ready = false;
		}

		if (wanted && native && _native is null)
		{
			DiagnosticLog.Write("[Map] starting the native map");

			_engine = engine;
			_created = System.Diagnostics.Stopwatch.StartNew();
			_nativeDrawn = false;

			// Marked until it has drawn: a native map that ends the app keeps the next start on the notice.
			MapSupport.Begin();

			_native =
				new Platforms.Android.NativeMapView
				{
					HorizontalOptions = LayoutOptions.Fill,
					VerticalOptions = LayoutOptions.Fill
				};

			_native.MessageReceived += OnNativeMessage;
			_grid.Children.Insert(0, _native);
		}
#endif

		if (wanted && !native && !attached)
		{
			DiagnosticLog.Write($"[Map] loading the map page ({engine})");

			_engine = engine;

			if (vector)
			{
				MapSupport.Begin();
			}

			_grid.Children.Insert(0, _web);
		}
		else if (!wanted)
		{
			DiagnosticLog.Write($"[Map] map not started: {MapSupport.Detail}");
		}

		bool shown = wanted && !_pageBlocked;

		_notice.IsVisible = !shown;

		ExtrasStrings strings = LocalizationService.Current.CurrentStrings.Extras;

		SemanticProperties.SetDescription(this, strings.MapTitle);

		_settingsButton.Text = strings.MapKeyOpenSettings;
		_bypassButton.Text = strings.MapBypass;
		_leafletButton.Text = strings.MapUseLeaflet;
		_noticeText.Text = block == MapBlock.Crashed ? strings.MapCrashed : strings.MapUnsupported;

		// What can be done about it: try the vector map anyway (it may work, or end the app: that is remembered), use
		// Leaflet, or look at the settings.
		_bypassButton.IsVisible = vector && (_pageBlocked || block != MapBlock.None);
		_leafletButton.IsVisible = vector;
	}

	/// <summary>The web view goes, a new one stands ready in its place.</summary>
	private void DropWeb(string reason)
	{
		DiagnosticLog.Write($"[Map] web view removed ({reason})");

		_grid.Children.Remove(_web);
		_web.RawMessageReceived -= OnRawMessage;
		MapSupport.Finish();

		// A removed web view keeps its native peer until collection: let it go here.
		WebBridge.Release(_web);

		_web = CreateWeb();
		_pageReady = false;
		_ready = false;
		_bootReceived = false;
		_pageBlocked = false;
	}

	/// <summary>The system ended the page: a new one takes its place and gets everything again.</summary>
	void IWebOwner.RestartWeb()
	{
		if (!_grid.Children.Contains(_web)) return;

		DropWeb("page ended by the system");
		ApplyAvailability();
	}

	private async void OnThemeChanged(object? sender, EventArgs e)
	{
		if (!IsNative)
		{
			WebBridge.PaintBackground(_web);
		}

		if (!_ready) return;

		try
		{
			await CallAsync("theme", WebBridge.CurrentTheme().ToJson());

			// Routes and markers carry theme colours too: the same scene again, in the new colours, without moving the view.
			if (_scene is { } scene)
			{
				await CallAsync("set", scene.ToJson(Theme.IsDark, MapScenes.Resolve, fit: false));
			}

			await PushLayersAsync();
		}
		catch (Exception ex) { DiagnosticLog.Write($"[Map] following the theme failed: {ex.Message}"); }
	}

	private void TryRaiseLayersChanged(string json)
	{
		try
		{
			Dictionary<string, bool> states = [with(StringComparer.Ordinal)];

			using (JsonDocument document = JsonDocument.Parse(json))
			{
				foreach (JsonProperty property in document.RootElement.EnumerateObject())
				{
					states[property.Name] = property.Value.ValueKind == JsonValueKind.True;
				}
			}

			MainThread.BeginInvokeOnMainThread(() => LayersChanged?.Invoke(this, states));
		}
		catch (Exception ex) { DiagnosticLog.Write($"[Map] layer states '{json}' failed: {ex.Message}"); }
	}

	// The page reports on a background thread; listeners touch views, so they are called on the UI thread.
	private void RaiseViewport(string json)
	{
		using JsonDocument document = JsonDocument.Parse(json);
		JsonElement root = document.RootElement;

		var viewport = new MapViewport(root.GetProperty("s").GetDouble(), root.GetProperty("w").GetDouble(),
			root.GetProperty("n").GetDouble(), root.GetProperty("e").GetDouble(),
			root.GetProperty("z").GetDouble(), root.GetProperty("lat").GetDouble(),
			root.GetProperty("lon").GetDouble());

		MainThread.BeginInvokeOnMainThread(() => ViewportChanged?.Invoke(this, viewport));
	}

	private async Task PushLayerAsync(string id)
	{
		if (!_ready || !_layers.TryGetValue(id, out MapScene? layer)) return;

		await CallAsync("layer", id, layer.ToJson(Theme.IsDark, MapScenes.Resolve));
	}

	private async Task PushLayersAsync()
	{
		// A copy: a layer that arrives for the first time while these are sent would change the collection
		// under the loop (it sends itself anyway).
		foreach (string id in (string[])[.. _layers.Keys])
		{
			await PushLayerAsync(id);
		}
	}

	private async Task PushModeAsync()
	{
		if (!_ready || _mode is not { } mode) return;

		string center =
			mode.Latitude is { } lat && mode.Longitude is { } lon
				? string.Create(System.Globalization.CultureInfo.InvariantCulture,
					$",\"center\":{{\"lat\":{lat},\"lon\":{lon},\"zoom\":{mode.Zoom}}}")
				: string.Empty;

		await CallAsync(
			"mode",
			$"{{\"explore\":{(mode.Explore ? "true" : "false")},\"pick\":{(mode.Pick ? "true" : "false")}{center}}}");

		// The mode is applied once; a later re-send must not move the view again.
		_mode = (mode.Explore, mode.Pick, null, null, mode.Zoom);
	}

	private async Task PushSceneAsync()
	{
		if (!_ready || _scene is not { } scene) return;

		bool sameWay = scene.Lines.Count > 0 && ReferenceEquals(scene.Lines, _drawnLines);

		if (await CallAsync("set", scene.ToJson(Theme.IsDark, MapScenes.Resolve, lines: !sameWay))) _drawnLines = scene.Lines;
	}

	/// <summary>The lines the map has drawn: a scene with the same ones does not say them again.</summary>
	private IReadOnlyList<MapLine>? _drawnLines;

	private Task<bool> CallAsync(string command, string? json)
	{
#if ANDROID
		if (_native is { } native)
		{
			native.Call(command, null, json);

			return Task.FromResult(true);
		}
#endif

		return WebBridge.CallAsync(_web, "ddMapCall", command, json, "Map");
	}

	private Task CallAsync(string command, string argument, string? json)
	{
#if ANDROID
		if (_native is { } native)
		{
			native.Call(command, argument, json);

			return Task.CompletedTask;
		}
#endif

		return WebBridge.CallAsync(_web, "ddMapCall", command, argument, json, "Map");
	}

#if IOS
	private double _pressY;

	// A press recognizer without a waiting time takes the finger at once, before the scroll view around the page can pan.
	// Positions count in the window: the chin moves with the drag.
	private void AttachChin(UIKit.UIView? view)
	{
		if (view is null || view.GestureRecognizers?.Length > 0) return;

		var self = new WeakReference<MapView>(this);

		view.AddGestureRecognizer(
			new UIKit.UILongPressGestureRecognizer((UIKit.UILongPressGestureRecognizer press) =>
			{
				if (!self.TryGetTarget(out MapView? map)) return;

				double y = press.LocationInView(null).Y;

				switch (press.State)
				{
					case UIKit.UIGestureRecognizerState.Began:
						map._pressY = y;
						map.BeginHeightDrag();
						break;

					case UIKit.UIGestureRecognizerState.Changed:
						map.MoveHeightDrag(y - map._pressY);
						break;

					default:
						map.EndHeightDrag();
						break;
				}
			})
			{
				MinimumPressDuration = 0,
				ShouldBegin = _ => self.TryGetTarget(out MapView? map) && map._resizableByGrip
			});
	}
#endif

#if WINDOWS
	private Microsoft.UI.Xaml.UIElement? _chinView;
	private double _pressY;

	// The chin's pointer events carry the drag: the pointer is captured at once, so the scroll view around
	// the page cannot pan it away while the height follows the pointer.
	private void AttachChin(Microsoft.UI.Xaml.UIElement? view)
	{
		if (ReferenceEquals(view, _chinView)) return;

		if (_chinView is not null)
		{
			_chinView.PointerPressed -= OnChinPressed;
			_chinView.PointerMoved -= OnChinMoved;
			_chinView.PointerReleased -= OnChinReleased;
			_chinView.PointerCaptureLost -= OnChinCaptureLost;
		}

		_chinView = view;

		if (view is null) return;

		view.PointerPressed += OnChinPressed;
		view.PointerMoved += OnChinMoved;
		view.PointerReleased += OnChinReleased;
		view.PointerCaptureLost += OnChinCaptureLost;
	}

	private void OnChinPressed(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
	{
		if (_chinView is not { } view
			|| !_resizableByGrip
			|| _draggingHeight
			|| !e.GetCurrentPoint(view).Properties.IsLeftButtonPressed)
		{
			return;
		}

		e.Handled = true;

		view.CapturePointer(e.Pointer);

		// The window's coordinates, not the chin's own: the chin moves with the drag, so a position measured
		// from it would stand still under the finger and the height would never follow.
		_pressY = e.GetCurrentPoint(null).Position.Y;

		BeginHeightDrag();
	}

	private void OnChinMoved(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
	{
		if (_chinView is null || !_draggingHeight) return;

		e.Handled = true;

		MoveHeightDrag(e.GetCurrentPoint(null).Position.Y - _pressY);
	}

	private void OnChinReleased(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
	{
		if (_chinView is not { } view || !_draggingHeight) return;

		e.Handled = true;

		view.ReleasePointerCapture(e.Pointer);

		EndHeightDrag();
	}

	private void OnChinCaptureLost(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e) =>
		EndHeightDrag();
#endif

#if ANDROID
	/// <summary>
	/// The chin's touch listener: it takes the whole drag (the scroll view around the page would claim a
	/// vertical drag of a child before any recognizer sees it) and keeps the parents from intercepting while
	/// the finger is down. Without the drag (the page-filling map) it stays out of the way: the chin scrolls
	/// the page as before.
	/// </summary>
	private sealed class ChinDragListener : Java.Lang.Object, Android.Views.View.IOnTouchListener
	{
		private readonly MapView _map;
		private float _downY;
		private float _density = 1;

		public ChinDragListener(MapView map) => _map = map;

		public bool OnTouch(Android.Views.View? view, Android.Views.MotionEvent? motion)
		{
			if (view is null || motion is null || !_map.ResizableByGrip) return false;

			switch (motion.ActionMasked)
			{
				case Android.Views.MotionEventActions.Down:
					// As long as the finger is down, no parent may intercept the drag.
					view.Parent?.RequestDisallowInterceptTouchEvent(true);

					// Screen coordinates: the chin moves with the drag, a position relative to it would not change.
					_downY = motion.RawY;
					_density = view.Resources?.DisplayMetrics?.Density ?? 1;

					_map.BeginHeightDrag();

					return true;

				case Android.Views.MotionEventActions.Move:
					_map.MoveHeightDrag((motion.RawY - _downY) / _density);

					return true;

				case Android.Views.MotionEventActions.Up:
				case Android.Views.MotionEventActions.Cancel:
					view.Parent?.RequestDisallowInterceptTouchEvent(false);

					_map.EndHeightDrag();

					return true;

				default:
					return true;
			}
		}
	}
#endif
}
