package org.ddjourneys.map;

import android.app.Activity;
import android.app.Application;
import android.content.Context;
import android.content.ContextWrapper;
import android.graphics.Bitmap;
import android.graphics.PointF;
import android.graphics.RectF;
import android.os.Bundle;
import android.os.Handler;
import android.os.Looper;
import android.util.TypedValue;
import android.view.Gravity;
import android.view.View;
import android.view.ViewGroup;
import android.widget.FrameLayout;
import android.widget.LinearLayout;
import android.widget.TextView;

import java.io.DataInputStream;
import java.io.File;
import java.io.FileInputStream;
import java.io.IOException;
import java.nio.charset.StandardCharsets;
import java.util.ArrayList;
import java.util.HashMap;
import java.util.HashSet;
import java.util.Iterator;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Locale;
import java.util.Map;
import java.util.Set;
import java.util.regex.Pattern;

import org.json.JSONArray;
import org.json.JSONException;
import org.json.JSONObject;

import org.maplibre.android.camera.CameraPosition;
import org.maplibre.android.camera.CameraUpdate;
import org.maplibre.android.camera.CameraUpdateFactory;
import org.maplibre.android.geometry.LatLng;
import org.maplibre.android.geometry.LatLngBounds;
import org.maplibre.android.maps.MapLibreMap;
import org.maplibre.android.maps.MapLibreMapOptions;
import org.maplibre.android.maps.MapView;
import org.maplibre.android.maps.Style;
import org.maplibre.android.style.expressions.Expression;
import org.maplibre.android.style.layers.BackgroundLayer;
import org.maplibre.android.style.layers.FillExtrusionLayer;
import org.maplibre.android.style.layers.FillLayer;
import org.maplibre.android.style.layers.Layer;
import org.maplibre.android.style.layers.LineLayer;
import org.maplibre.android.style.layers.PropertyFactory;
import org.maplibre.android.style.layers.SymbolLayer;
import org.maplibre.android.style.layers.TransitionOptions;
import org.maplibre.android.style.sources.GeoJsonSource;
import org.maplibre.geojson.Feature;
import org.maplibre.geojson.Point;

/**
 * The native map of the app on Android (MapLibre Native). It speaks the web map page's protocol: the app
 * calls {@link #call(String, String, String)} with the page's commands (init, theme, set, focus, layer,
 * layers, mode, key, online, labels) and the same JSON, and hears back through {@link DdMapListener} with the page's
 * messages. The basemap is CARTO's vector style with the user's key, else (no key, or a key CARTO refuses)
 * the key-less OpenFreeMap style, and - without a network, when the city map was downloaded - OpenFreeMap's
 * style and tiles kept on the device; every basemap is recoloured from the app theme like the page does it. Markers, names
 * and zone numbers are drawn as bitmaps in the app's own fonts and colours; routes and zones are map layers.
 */
public final class DdNativeMap extends FrameLayout {
	private static final String CARTO_STYLE = "https://basemaps.cartocdn.com/gl/%s-gl-style/style.json";
	private static final String FREE_STYLE = "https://tiles.openfreemap.org/styles/positron";
	private static final String NONE = "dd-none";
	private static final String LINES = "dd-lines";
	private static final String CASING = "dd-casing";
	private static final double LABEL_ZOOM = 14.2;
	private static final double SITE_ZOOM = 13;
	private static final double ZONE_ZOOM = 9;

	private static final Pattern WATER = Pattern.compile("water");
	private static final Pattern BUILDING = Pattern.compile("building");
	private static final Pattern PARK = Pattern.compile("park|green|wood|forest|grass|garden|golf|cemetery|pitch|recreation|scrub|meadow|farm");
	private static final Pattern LAND = Pattern.compile("landcover|landuse|residential|hospital|school|university|industrial|commercial|aeroway|airport");
	private static final Pattern WATERWAY = Pattern.compile("waterway|river|stream|canal|water");
	private static final Pattern BOUNDARY = Pattern.compile("boundary|admin|border");
	private static final Pattern RAIL = Pattern.compile("rail|tram|subway|transit|funicular|cable");
	private static final Pattern CASE = Pattern.compile("casing|outline|border");
	private static final Pattern MAJOR = Pattern.compile("motorway|trunk|primary|secondary");
	private static final Pattern ROAD = Pattern.compile("road|street|tertiary|minor|service|residential|link|path|track|pedestrian|bridge|tunnel|highway|aeroway");
	private static final Pattern MUTED = Pattern.compile("housenumber|poi|rail|transit|station|road|street|path|waterway");
	private static final Pattern ON_WATER = Pattern.compile("water|ocean|sea|lake|river");

	/** The address every file of the city map has in its kept style (CityTiles.Address): here its folder takes that place. */
	private static final String CITY = "ddcity://city/";

	private enum Basemap { CARTO, FREE, OFFLINE }

	/** One set of markers: the scene's, or one layer's (stops, parking, bikes, vehicles ...). */
	private static final class Store {
		final String id;
		final boolean interactive;
		final int rank;
		JSONArray markers = new JSONArray();
		double minZoom;
		final Set<String> images = new HashSet<>();
		final Map<String, JSONObject> byId = new HashMap<>();

		Store(String id, boolean interactive, int rank) {
			this.id = id;
			this.interactive = interactive;
			this.rank = rank;
		}

		String source() {
			return "dd-m-" + id;
		}

		String icons() {
			return "dd-mi-" + id;
		}

		String labels() {
			return "dd-ml-" + id;
		}
	}

	private final Handler handler = new Handler(Looper.getMainLooper());
	private DdMapListener listener;
	private MapView mapView;
	private MapLibreMap map;
	private Style style;
	private boolean styleReady;
	private Basemap basemap = Basemap.CARTO;
	private String styleUrl = "";
	private String labelAnchor;
	private Map<String, Object> textSizes;
	private MapPaint paint;
	private MapControls controls;
	private boolean log;
	private boolean online = true;
	private String offlineDir = "";
	private String offlineNote = "";
	private boolean autoFit = true;
	private boolean wantFit;
	private CameraPosition start;
	private boolean explore;
	private boolean pick;
	private boolean destroyed;
	private boolean started;
	private boolean resumed;
	private boolean activityStarted = true;
	private int errors;
	private JSONObject scene = new JSONObject();
	private final LinkedHashMap<String, JSONObject> layers = new LinkedHashMap<>();
	private final LinkedHashMap<String, Store> stores = new LinkedHashMap<>();
	private final Map<String, Bitmap> bitmaps = new HashMap<>();
	private final Set<String> styleImages = new HashSet<>();
	private final Map<String, Set<String>> zoneImages = new HashMap<>();
	private Application.ActivityLifecycleCallbacks lifecycle;
	private final Runnable rejected = this::onKeyRejected;
	private final Runnable report = this::reportView;
	private final Runnable repaint = this::repaint;

	private LinearLayout popup;
	private TextView popupTitle;
	private TextView popupSubtitle;
	private LatLng popupAt;
	private boolean panelOpen;
	private boolean over;

	public DdNativeMap(Context context, DdMapListener listener) {
		super(context);

		this.listener = listener;

		// Until the theme arrives with init, the view stays clear: the host's page colour shows through.
		setBackgroundColor(0);

		handler.post(() -> send("ready"));
	}

	// ---- the protocol ----

	/** One command of the map page's protocol; id is only used by "layer". Errors are reported, never thrown. */
	public void call(String command, String id, String json) {
		if (destroyed || command == null) {
			return;
		}

		try {
			JSONObject arg = json == null || json.isEmpty() || json.charAt(0) != '{' ? null : new JSONObject(json);

			switch (command) {
				case "init":
					init(arg);
					break;
				case "theme":
					setTheme(arg);
					break;
				case "set":
					setScene(arg);
					break;
				case "focus":
					focus(json == null ? null : new JSONArray("[" + json + "]").optString(0, null));
					break;
				case "layer":
					setLayer(id, arg);
					break;
				case "layers":
					setRows(arg);
					break;
				case "mode":
					setMode(arg);
					break;
				case "key":
					setKey(arg == null ? "" : arg.optString("key", ""));
					break;
				case "online":
					setOnline(arg);
					break;
				case "labels":
					setLabels(arg);
					break;
				default:
					break;
			}
		} catch (JSONException | RuntimeException e) {
			dd("call " + command + " threw: " + e);
			send("error:" + command + ": " + e.getMessage());
		}
	}

	/** Releases the map at once (the app's view is gone); nothing happens after this. */
	public void destroy() {
		if (destroyed) {
			return;
		}

		destroyed = true;
		handler.removeCallbacksAndMessages(null);
		MapNet.removeOnRejected(rejected);
		unregisterLifecycle();

		if (mapView != null) {
			try {
				if (resumed) {
					mapView.onPause();
				}

				if (started) {
					mapView.onStop();
				}

				mapView.onDestroy();
			} catch (RuntimeException e) {
				// Already torn down by the system.
			}
		}

		resumed = false;
		started = false;
		mapView = null;
		map = null;
		style = null;
		listener = null;
		bitmaps.clear();
		removeAllViews();
	}

	private void send(String message) {
		DdMapListener target = listener;

		if (target != null && !destroyed) {
			target.onMessage(message);
		}
	}

	private void dd(String text) {
		if (log) {
			send("log:" + text);
		}
	}

	// ---- lifecycle ----

	@Override
	protected void onAttachedToWindow() {
		super.onAttachedToWindow();
		registerLifecycle();
		syncLifecycle();
	}

	@Override
	protected void onDetachedFromWindow() {
		unregisterLifecycle();
		pauseMap();
		super.onDetachedFromWindow();
	}

	/** A map nobody sees (a hidden tab, a hidden ancestor) is stopped like one in the background: no render thread. */
	private boolean shown = true;

	@Override
	public void onVisibilityAggregated(boolean isVisible) {
		super.onVisibilityAggregated(isVisible);
		shown = isVisible;
		syncLifecycle();
	}

	private void syncLifecycle() {
		if (mapView == null || destroyed) {
			return;
		}

		if (isAttachedToWindow() && activityStarted && shown) {
			if (!started) {
				mapView.onStart();
				started = true;
			}

			if (!resumed) {
				mapView.onResume();
				resumed = true;
			}
		} else {
			pauseMap();
		}
	}

	private void pauseMap() {
		if (mapView == null) {
			return;
		}

		if (resumed) {
			mapView.onPause();
			resumed = false;
		}

		if (started) {
			mapView.onStop();
			started = false;
		}
	}

	private Activity activity() {
		Context c = getContext();

		while (c instanceof ContextWrapper) {
			if (c instanceof Activity) {
				return (Activity) c;
			}

			c = ((ContextWrapper) c).getBaseContext();
		}

		return null;
	}

	/** The map follows its activity: stopped in the background, started again in front. */
	private void registerLifecycle() {
		final Activity owner = activity();

		if (owner == null || lifecycle != null) {
			return;
		}

		lifecycle = new Application.ActivityLifecycleCallbacks() {
			@Override
			public void onActivityCreated(Activity a, Bundle b) {
			}

			@Override
			public void onActivityStarted(Activity a) {
				if (a == owner) {
					activityStarted = true;
					syncLifecycle();
				}
			}

			@Override
			public void onActivityResumed(Activity a) {
			}

			@Override
			public void onActivityPaused(Activity a) {
			}

			@Override
			public void onActivityStopped(Activity a) {
				if (a == owner) {
					activityStarted = false;
					syncLifecycle();
				}
			}

			@Override
			public void onActivitySaveInstanceState(Activity a, Bundle b) {
			}

			@Override
			public void onActivityDestroyed(Activity a) {
			}
		};

		// Detached while the activity was stopped, the last word heard may be "stopped"; a stopped one is not shown anyway.
		activityStarted = true;
		owner.getApplication().registerActivityLifecycleCallbacks(lifecycle);
	}

	private void unregisterLifecycle() {
		Activity owner = activity();

		if (owner != null && lifecycle != null) {
			owner.getApplication().unregisterActivityLifecycleCallbacks(lifecycle);
		}

		lifecycle = null;
	}

	// ---- init and the basemap ----

	private void init(JSONObject arg) throws JSONException {
		if (arg == null || mapView != null) {
			return;
		}

		log = arg.optBoolean("log", false);
		online = arg.optBoolean("online", true);
		offlineDir = arg.optString("offline", "");
		autoFit = arg.optBoolean("autoFit", true);

		MapNet.start(getContext(), arg.optString("agent", "DDjourneys"));
		MapNet.setKey(arg.optString("key", ""));
		MapNet.addOnRejected(rejected);

		paint = new MapPaint(getContext(), arg.optJSONObject("theme"));
		setBackgroundColor(paint.bg);

		MapLibreMapOptions options = MapLibreMapOptions.createFromAttributes(getContext())
			.textureMode(true)
			.foregroundLoadColor(paint.bg)
			.logoEnabled(false)
			.attributionEnabled(false)
			.compassEnabled(false)
			.rotateGesturesEnabled(false)
			.tiltGesturesEnabled(false)
			.maxZoomPreference(19)
			.camera(new CameraPosition.Builder().target(new LatLng(51.0504, 13.7373)).zoom(12).build());

		mapView = new MapView(getContext(), options);
		addView(mapView, 0, new LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.MATCH_PARENT));
		mapView.onCreate(null);
		syncLifecycle();

		controls = new MapControls(getContext(), this, controlHost());
		controls.setPaint(paint);
		setLabels(arg.optJSONObject("labels"));
		controls.setAuto(autoFit);

		buildPopup();

		mapView.addOnDidFailLoadingMapListener(this::onStyleFailed);

		// The first frame the GL renderer finished: the device can draw the map (said once, offline too).
		// A lambda, not an anonymous class: the binding step parses every class file of this package, and an anonymous
		// class implementing a MapLibre type (Bind="false", unknown to it) is reported as BG8605.
		final MapView.OnDidFinishRenderingFrameListener[] firstFrame = new MapView.OnDidFinishRenderingFrameListener[1];
		firstFrame[0] = (fully, encoding, rendering) -> {
			if (mapView != null && firstFrame[0] != null) {
				mapView.removeOnDidFinishRenderingFrameListener(firstFrame[0]);
			}

			firstFrame[0] = null;
			handler.post(() -> send("drawn"));
		};
		mapView.addOnDidFinishRenderingFrameListener(firstFrame[0]);

		// Fitting needs the view's size: a fit asked for before the first layout happens after it.
		mapView.addOnLayoutChangeListener((v, l, t, r, b, ol, ot, or, ob) -> {
			if (r - l == or - ol && b - t == ob - ot) {
				return;
			}

			if (wantFit && styleReady) {
				wantFit = false;
				fit();
			}

			// MapLibre draws one frame after a change of size, and that one still goes into a buffer of the old size: stretched
			// and coarse until the map is moved. The next frames have the new size.
			handler.removeCallbacks(repaint);
			handler.postDelayed(repaint, 60);
			handler.postDelayed(repaint, 400);
		});

		dd("native map: init (key " + (MapNet.key().isEmpty() ? "missing" : "set") + ", online " + online + ", city map " + (offlineDir.isEmpty() ? "none" : offlineDir) + ")");

		mapView.getMapAsync(m -> {
			if (destroyed) {
				return;
			}

			map = m;

			if (start != null) {
				map.moveCamera(CameraUpdateFactory.newCameraPosition(start));
			}

			map.getUiSettings().setRotateGesturesEnabled(false);
			map.getUiSettings().setTiltGesturesEnabled(false);
			map.getUiSettings().setCompassEnabled(false);
			map.getUiSettings().setLogoEnabled(false);
			map.getUiSettings().setAttributionEnabled(false);

			map.addOnCameraMoveStartedListener(reason -> {
				// Moving the map by hand ends automatic fitting (a fixed view is what the person asked for).
				if (reason == MapLibreMap.OnCameraMoveStartedListener.REASON_API_GESTURE && autoFit) {
					setAuto(false);
				}

				controls.closePopups();
			});
			map.addOnCameraMoveListener(this::placePopup);
			map.addOnCameraIdleListener(() -> {
				placePopup();
				handler.removeCallbacks(report);
				handler.postDelayed(report, 300);
			});
			map.addOnMapClickListener(this::onMapClick);

			loadStyle(basemapToTry());
		});
	}

	private void repaint() {
		if (map != null && !destroyed) {
			map.triggerRepaint();
		}
	}

	private MapControls.Host controlHost() {
		return new MapControls.Host() {
			@Override
			public void zoom(boolean in) {
				// The zoom buttons are the person's move: Auto-fit ends, as with the page's own control.
				if (autoFit) {
					setAuto(false);
				}

				if (map != null) {
					move(in ? CameraUpdateFactory.zoomIn() : CameraUpdateFactory.zoomOut(), 250);
				}
			}

			@Override
			public void fitNow() {
				fit();
			}

			@Override
			public void toggleAuto() {
				setAuto(!autoFit);
				send("auto:" + autoFit);

				if (autoFit) {
					fit();
				}
			}

			@Override
			public void layersChanged(String linkId) {
				postLayers(linkId);
			}

			@Override
			public void panelOpen(boolean open) {
				panelOpen = open;
				reportOver();
			}

			@Override
			public void open(String url) {
				send("open:" + url);
			}
		};
	}

	private void setAuto(boolean on) {
		autoFit = on;

		if (controls != null) {
			controls.setAuto(on);
		}
	}

	/** The words of the controls, in the language of now. */
	private void setLabels(JSONObject arg) {
		JSONObject labels = arg == null ? new JSONObject() : arg;

		offlineNote = labels.optString("offlineTile", "");

		if (controls == null) {
			return;
		}

		controls.setLabels(
			labels.optString("autoFit", "Auto-fit"),
			labels.optString("fitNow", "Fit"),
			labels.optString("info", "Map data"),
			labels.optString("zoomIn", "Zoom in"),
			labels.optString("zoomOut", "Zoom out"));

		if (basemap == Basemap.OFFLINE) {
			controls.setNote(offlineNote);
		}
	}

	/** The network went or came back: the city map stands in, or the real map (which may never have arrived) starts over. */
	private void setOnline(JSONObject arg) {
		if (arg == null) {
			return;
		}

		online = arg.optBoolean("online", true);
		offlineDir = arg.optString("offline", "");
		errors = 0;

		Basemap wanted = basemapToTry();

		if (map != null && (wanted != basemap || (online && !styleReady))) {
			loadStyle(wanted);
		}
	}

	/** The city map without a network, CARTO when a key is set and not refused, else the key-less style. */
	private Basemap basemapToTry() {
		return !online && hasCityMap() ? Basemap.OFFLINE : MapNet.key().isEmpty() || MapNet.isRejected() ? Basemap.FREE : Basemap.CARTO;
	}

	private void loadStyle(Basemap which) {
		if (map == null || destroyed) {
			return;
		}

		basemap = which;
		styleReady = false;
		style = null;
		styleImages.clear();
		textSizes = null;

		Style.Builder builder;

		switch (which) {
			case CARTO:
				styleUrl = String.format(Locale.ROOT, CARTO_STYLE, paint.dark ? "dark-matter" : "voyager");
				builder = new Style.Builder().fromUri(styleUrl);
				break;
			case FREE:
				styleUrl = FREE_STYLE;
				builder = new Style.Builder().fromUri(styleUrl);
				break;
			default:
				styleUrl = "city map";
				builder = new Style.Builder().fromJson(cityStyle());
				break;
		}

		dd("native map: style " + which + " " + styleUrl);
		controls.setNote(which == Basemap.OFFLINE ? offlineNote : null);
		controls.setCredits(credits(which));

		map.setStyle(builder, this::onStyleLoaded);
	}

	/** The style failed: CARTO falls back to the key-less style, that to the city map when it is on the device. */
	private void onStyleFailed(String message) {
		dd("native map: style " + basemap + " failed: " + message);

		if (errors++ < 15) {
			send("error:" + message);
		}

		if (basemap == Basemap.CARTO) {
			loadStyle(Basemap.FREE);
		} else if (basemap == Basemap.FREE && hasCityMap()) {
			loadStyle(Basemap.OFFLINE);
		}
	}

	/** CARTO refused the key: said once (the app shows it in Settings), and the map goes on without it. */
	private void onKeyRejected() {
		if (destroyed) {
			return;
		}

		send("keyrejected");

		if (basemap == Basemap.CARTO) {
			loadStyle(Basemap.FREE);
		}
	}

	private void setKey(String key) {
		MapNet.setKey(key);
		errors = 0;

		Basemap wanted = basemapToTry();

		if (map != null && (wanted != basemap || wanted == Basemap.CARTO)) {
			loadStyle(wanted);
		}
	}

	private boolean hasCityMap() {
		return !offlineDir.isEmpty() && new File(offlineDir, "style.json").isFile();
	}

	/** The kept style, its files read straight from the device. */
	private String cityStyle() {
		File file = new File(offlineDir, "style.json");

		try (DataInputStream in = new DataInputStream(new FileInputStream(file))) {
			byte[] bytes = new byte[(int) file.length()];

			in.readFully(bytes);

			String kept = new String(bytes, StandardCharsets.UTF_8);

			return kept.replace(CITY, "file://" + offlineDir + "/");
		} catch (IOException e) {
			return "{\"version\":8,\"sources\":{},\"layers\":[]}";
		}
	}

	private List<MapControls.Credit> credits(Basemap which) {
		List<MapControls.Credit> parts = new ArrayList<>();

		if (which != Basemap.CARTO) {
			parts.add(new MapControls.Credit("OpenFreeMap", "https://openfreemap.org"));
			parts.add(new MapControls.Credit(" © ", null));
			parts.add(new MapControls.Credit("OpenMapTiles", "https://www.openmaptiles.org/"));
			parts.add(new MapControls.Credit(" · Data from ", null));
			parts.add(new MapControls.Credit("OpenStreetMap", "https://www.openstreetmap.org/copyright"));
		} else {
			parts.add(new MapControls.Credit("© ", null));
			parts.add(new MapControls.Credit("OpenStreetMap", "https://www.openstreetmap.org/copyright"));
			parts.add(new MapControls.Credit(" contributors © ", null));
			parts.add(new MapControls.Credit("CARTO", "https://carto.com/attributions"));
		}

		parts.add(new MapControls.Credit(" · ", null));
		parts.add(new MapControls.Credit("MapLibre", "https://maplibre.org"));
		parts.add(new MapControls.Credit(" · P+R: VVO · Bikes: Nextbike, Lime", null));

		return parts;
	}

	private void onStyleLoaded(Style loaded) {
		if (destroyed || map == null) {
			return;
		}

		style = loaded;
		styleReady = true;
		errors = 0;

		// Our own colours apply at once: no fade from the style's colours into the app's.
		loaded.setTransition(new TransitionOptions(0, 0, false));

		recolor();
		labelAnchor = firstLabelLayer();
		addImage(NONE, paint.none());
		buildLines();
		drawLines();

		for (String id : layers.keySet()) {
			drawShapes(id);
		}

		for (Store store : stores.values()) {
			buildStore(store);
			syncStore(store);
		}

		dd("native map: style ready (" + basemap + "), " + loaded.getLayers().size() + " layers");

		if (wantFit) {
			wantFit = false;
			fit();
		}

		reportView();
	}

	// ---- recolouring (the page's recolor) ----

	private Map<String, Object> textSizes() {
		if (textSizes != null || style == null) {
			return textSizes;
		}

		textSizes = new HashMap<>();

		try {
			JSONArray all = new JSONObject(style.getJson()).optJSONArray("layers");

			for (int i = 0; all != null && i < all.length(); i++) {
				JSONObject layer = all.optJSONObject(i);
				JSONObject layout = layer == null ? null : layer.optJSONObject("layout");

				if (layout != null && layout.has("text-field")) {
					textSizes.put(layer.optString("id"), layout.has("text-size") ? layout.get("text-size") : Double.valueOf(16));
				}
			}
		} catch (JSONException | RuntimeException e) {
			dd("native map: style text sizes unreadable: " + e.getMessage());
		}

		return textSizes;
	}

	/** Scales the outputs of a text size: a number, a zoom function's stops, or an interpolate/step expression. */
	private static Object scaleSize(Object v, double k) throws JSONException {
		if (v instanceof Number) {
			return ((Number) v).doubleValue() * k;
		}

		if (v instanceof JSONArray) {
			JSONArray a = (JSONArray) v;
			String head = a.optString(0, "");
			JSONArray out = new JSONArray();

			for (int i = 0; i < a.length(); i++) {
				Object x = a.get(i);
				boolean output = head.startsWith("interpolate")
					? i >= 4 && i % 2 == 0
					: "step".equals(head) && (i == 2 || (i >= 4 && i % 2 == 0));

				out.put(output ? scaleSize(x, k) : x);
			}

			return out;
		}

		if (v instanceof JSONObject) {
			// A legacy zoom function: the same curve as an expression, its outputs scaled.
			JSONObject f = (JSONObject) v;
			JSONArray stops = f.optJSONArray("stops");

			if (stops == null) {
				return v;
			}

			boolean interval = "interval".equals(f.optString("type"));
			JSONArray out = interval
				? new JSONArray().put("step").put(new JSONArray().put("zoom"))
				: new JSONArray().put("interpolate").put(new JSONArray().put("exponential").put(f.optDouble("base", 1))).put(new JSONArray().put("zoom"));

			for (int i = 0; i < stops.length(); i++) {
				JSONArray stop = stops.getJSONArray(i);

				if (interval && i == 0) {
					out.put(scaleSize(stop.get(1), k));
				}

				if (!interval || i > 0) {
					out.put(stop.get(0));
					out.put(scaleSize(stop.get(1), k));
				}
			}

			return out;
		}

		return v;
	}

	private void recolor() {
		if (style == null || paint == null) {
			return;
		}

		int land = paint.bg;
		int water = paint.water();
		int park = paint.park();
		int landAlt = paint.landAlt();
		int building = paint.building();
		int buildingEdge = paint.buildingEdge();
		int roadMinor = paint.roadMinor();
		int roadMajor = paint.roadMajor();
		int casing = paint.casing();
		int rail = paint.rail();
		int boundary = paint.boundary();
		double k = Math.min(1.8, 1.15 * paint.fontScale);
		Map<String, Object> sizes = textSizes();

		for (Layer layer : style.getLayers()) {
			String id = layer.getId();

			if (id.startsWith("dd-")) {
				continue;
			}

			String name = id.toLowerCase(Locale.ROOT);

			try {
				if (layer instanceof BackgroundLayer) {
					layer.setProperties(PropertyFactory.backgroundColor(land));
				} else if (layer instanceof FillLayer) {
					if (WATER.matcher(name).find()) {
						layer.setProperties(PropertyFactory.fillColor(water));
					} else if (BUILDING.matcher(name).find()) {
						layer.setProperties(PropertyFactory.fillColor(building), PropertyFactory.fillOutlineColor(buildingEdge));
					} else if (PARK.matcher(name).find()) {
						layer.setProperties(PropertyFactory.fillColor(park));
					} else if (LAND.matcher(name).find()) {
						layer.setProperties(PropertyFactory.fillColor(landAlt));
					}
				} else if (layer instanceof FillExtrusionLayer) {
					layer.setProperties(PropertyFactory.fillExtrusionColor(building));
				} else if (layer instanceof LineLayer) {
					Integer color = null;

					if (WATERWAY.matcher(name).find()) {
						color = water;
					} else if (BOUNDARY.matcher(name).find()) {
						color = boundary;
					} else if (RAIL.matcher(name).find()) {
						color = rail;
					} else if (BUILDING.matcher(name).find()) {
						color = buildingEdge;
					} else if (CASE.matcher(name).find()) {
						color = casing;
					} else if (MAJOR.matcher(name).find()) {
						color = roadMajor;
					} else if (ROAD.matcher(name).find()) {
						color = roadMinor;
					}

					if (color != null) {
						layer.setProperties(PropertyFactory.lineColor(color));
					}
				} else if (layer instanceof SymbolLayer) {
					boolean muted = MUTED.matcher(name).find();
					boolean onWater = ON_WATER.matcher(name).find();

					layer.setProperties(
						PropertyFactory.textColor(onWater ? paint.waterLabel() : (muted ? paint.inkMuted : paint.ink)),
						PropertyFactory.textHaloColor(paint.bg),
						PropertyFactory.textHaloWidth(1.5f),
						PropertyFactory.textHaloBlur(0.5f));

					// Basemap labels keep the style's glyphs; their size follows the OS text size, a little larger than the style's own.
					Object size = sizes == null ? null : sizes.get(id);

					if (size != null) {
						Object scaled = scaleSize(size, k);

						if (scaled instanceof Number) {
							layer.setProperties(PropertyFactory.textSize(((Number) scaled).floatValue()));
						} else if (scaled instanceof JSONArray) {
							layer.setProperties(PropertyFactory.textSize(Expression.raw(scaled.toString())));
						}
					}
				}
			} catch (JSONException | RuntimeException e) {
				// A layer that refuses a property keeps its own colour.
			}
		}
	}

	/** Our layers go above the ground and below the first label after it (the page's firstLabelLayer). */
	private String firstLabelLayer() {
		List<Layer> all = style.getLayers();
		int ground = -1;

		for (int i = 0; i < all.size(); i++) {
			Layer layer = all.get(i);

			if (!(layer instanceof SymbolLayer) && !layer.getId().startsWith("dd-")) {
				ground = i;
			}
		}

		for (int j = ground + 1; j < all.size(); j++) {
			Layer layer = all.get(j);

			if (layer instanceof SymbolLayer && !layer.getId().startsWith("dd-")) {
				return layer.getId();
			}
		}

		return null;
	}

	private void addBelow(Layer layer, String below) {
		if (below != null && style.getLayer(below) != null) {
			style.addLayerBelow(layer, below);
		} else {
			style.addLayer(layer);
		}
	}

	// ---- theme ----

	private void setTheme(JSONObject arg) {
		if (arg == null || paint == null) {
			return;
		}

		boolean wasDark = paint.dark;

		paint = new MapPaint(getContext(), arg);
		setBackgroundColor(paint.bg);
		controls.setPaint(paint);
		restylePopup();

		// Every bitmap was drawn in the old colours: drawn again on the next use (the same names overwrite the old pictures).
		bitmaps.clear();
		styleImages.clear();

		// Light to dark or back: the style is loaded again for every basemap. The key-less one is only recoloured,
		// and what the dark pass had painted stayed under the light one (a blue tint a newly opened map never had).
		if (wasDark != paint.dark) {
			loadStyle(basemap);

			return;
		}

		if (!styleReady) {
			return;
		}

		recolor();
		addImage(NONE, paint.none());
		drawLines();

		for (String id : layers.keySet()) {
			drawShapes(id);
		}

		for (Store store : stores.values()) {
			syncStore(store);
		}
	}

	// ---- route lines ----

	private void buildLines() {
		if (style.getSource(LINES) == null) {
			style.addSource(new GeoJsonSource(LINES, "{\"type\":\"FeatureCollection\",\"features\":[]}"));
		}

		Expression solid = Expression.raw("[\"!\",[\"get\",\"dashed\"]]");

		LineLayer casing = new LineLayer(CASING, LINES);
		casing.setFilter(solid);
		casing.setProperties(
			PropertyFactory.lineCap("round"),
			PropertyFactory.lineJoin("round"),
			PropertyFactory.lineWidth(Expression.raw("[\"+\",[\"get\",\"weight\"],4]")),
			PropertyFactory.lineOpacity(Expression.raw("[\"get\",\"opacity\"]")));

		LineLayer line = new LineLayer("dd-line", LINES);
		line.setFilter(solid);
		line.setProperties(
			PropertyFactory.lineCap("round"),
			PropertyFactory.lineJoin("round"),
			PropertyFactory.lineColor(Expression.raw("[\"to-color\",[\"get\",\"color\"]]")),
			PropertyFactory.lineWidth(Expression.raw("[\"get\",\"weight\"]")),
			PropertyFactory.lineOpacity(Expression.raw("[\"get\",\"opacity\"]")));

		LineLayer dash = new LineLayer("dd-line-dash", LINES);
		dash.setFilter(Expression.raw("[\"get\",\"dashed\"]"));
		dash.setProperties(
			PropertyFactory.lineJoin("round"),
			PropertyFactory.lineColor(Expression.raw("[\"to-color\",[\"get\",\"color\"]]")),
			PropertyFactory.lineWidth(Expression.raw("[\"get\",\"weight\"]")),
			PropertyFactory.lineOpacity(Expression.raw("[\"get\",\"opacity\"]")),
			PropertyFactory.lineDasharray(new Float[] { 1.2f, 1.6f }));

		addBelow(casing, labelAnchor);
		addBelow(line, labelAnchor);
		addBelow(dash, labelAnchor);
	}

	private void drawLines() {
		if (!styleReady || style == null) {
			return;
		}

		Layer casing = style.getLayer(CASING);

		if (casing != null) {
			casing.setProperties(PropertyFactory.lineColor(paint.routeCasing()));
		}

		GeoJsonSource source = (GeoJsonSource) style.getSource(LINES);

		if (source == null) {
			return;
		}

		JSONArray features = new JSONArray();
		JSONArray lines = scene.optJSONArray("lines");

		try {
			for (int i = 0; lines != null && i < lines.length(); i++) {
				JSONObject line = lines.optJSONObject(i);
				JSONArray points = line == null ? null : line.optJSONArray("points");

				if (points == null || points.length() < 2) {
					continue;
				}

				features.put(new JSONObject()
					.put("type", "Feature")
					.put("properties", new JSONObject()
						.put("color", line.optString("color", MapPaint.hex(paint.accent)))
						.put("weight", line.optDouble("weight", 5))
						.put("dashed", line.optBoolean("dashed", false))
						.put("opacity", line.optDouble("opacity", 1)))
					.put("geometry", new JSONObject().put("type", "LineString").put("coordinates", lonLat(points))));
			}

			source.setGeoJson(new JSONObject().put("type", "FeatureCollection").put("features", features).toString());
		} catch (JSONException e) {
			dd("native map: lines not drawn: " + e.getMessage());
		}
	}

	/** [[lat, lon], ...] of the app to GeoJSON's [[lon, lat], ...]. */
	private static JSONArray lonLat(JSONArray points) throws JSONException {
		JSONArray out = new JSONArray();

		for (int i = 0; i < points.length(); i++) {
			JSONArray pt = points.getJSONArray(i);

			out.put(new JSONArray().put(pt.getDouble(1)).put(pt.getDouble(0)));
		}

		return out;
	}

	/** A path of a layer: whole 1/100000 degrees, the first point, then every point's distance from the one before. */
	private static JSONArray path(JSONArray flat) throws JSONException {
		JSONArray out = new JSONArray();
		int lat = 0;
		int lon = 0;

		for (int i = 0; i + 1 < flat.length(); i += 2) {
			lat += flat.getInt(i);
			lon += flat.getInt(i + 1);
			out.put(new JSONArray().put(lon / 1e5).put(lat / 1e5));
		}

		return out;
	}

	private static JSONObject border(JSONObject borders, String kind) throws JSONException {
		JSONArray paths = borders == null ? null : borders.optJSONArray(kind);
		JSONArray lines = new JSONArray();

		for (int i = 0; paths != null && i < paths.length(); i++) {
			lines.put(path(paths.getJSONArray(i)));
		}

		return new JSONObject()
			.put("type", "Feature")
			.put("properties", new JSONObject().put("kind", kind).put("color", borders == null ? "#000000" : borders.optString("color")))
			.put("geometry", new JSONObject().put("type", "MultiLineString").put("coordinates", lines));
	}

	// ---- layers: shapes (zones), their labels, and their markers ----

	private void setLayer(String id, JSONObject payload) {
		if (id == null || id.isEmpty()) {
			return;
		}

		JSONObject value = payload == null ? new JSONObject() : payload;

		layers.put(id, value);

		Store store = stores.get(id);

		if (store == null) {
			store = new Store(id, true, "vehicles".equals(id) ? 3 : 1);
			stores.put(id, store);

			if (styleReady) {
				buildStore(store);
			}
		}

		store.markers = value.optJSONArray("markers") == null ? new JSONArray() : value.optJSONArray("markers");
		store.minZoom = value.optDouble("minZoom", 0);

		if (!styleReady) {
			return;
		}

		drawShapes(id);
		applyMinZoom(store);
		syncStore(store);
	}

	private void drawShapes(String id) {
		JSONObject payload = layers.get(id);
		JSONArray polygons = payload == null ? null : payload.optJSONArray("polygons");
		String sourceId = "dd-poly-" + id;
		String fillId = "dd-" + id + "-fill";
		String edgeId = sourceId + "-b";
		String labelId = "dd-zl-" + id;
		boolean any = polygons != null && polygons.length() > 0;

		if (!any && style.getSource(sourceId) == null) {
			return;
		}

		try {
			JSONArray features = new JSONArray();
			JSONArray labelFeatures = new JSONArray();
			Set<String> images = new HashSet<>();

			for (int i = 0; polygons != null && i < polygons.length(); i++) {
				JSONObject poly = polygons.getJSONObject(i);
				JSONArray rings = poly.getJSONArray("rings");
				JSONArray parts = new JSONArray();

				// Every ring is a part of its own (a zone has no holes).
				for (int r = 0; r < rings.length(); r++) {
					parts.put(new JSONArray().put(path(rings.getJSONArray(r))));
				}

				features.put(new JSONObject()
					.put("type", "Feature")
					.put("properties", new JSONObject()
						.put("fill", poly.optString("color", MapPaint.hex(paint.accent)))
						.put("op", poly.optDouble("opacity", 0.12)))
					.put("geometry", new JSONObject().put("type", "MultiPolygon").put("coordinates", parts)));

				String label = poly.optString("label", "");
				JSONArray at = poly.optJSONArray("at");

				if (!label.isEmpty() && at != null && at.length() == 2) {
					String key = "dd-z|" + label;

					if (!bitmaps.containsKey(key)) {
						bitmaps.put(key, paint.label(label, 0.8f, true, false));
					}

					addImage(key, bitmaps.get(key));
					images.add(key);
					labelFeatures.put(new JSONObject()
						.put("type", "Feature")
						.put("properties", new JSONObject().put("ic", key))
						.put("geometry", new JSONObject().put("type", "Point").put("coordinates", new JSONArray().put(at.getDouble(1)).put(at.getDouble(0)))));
				}
			}

			JSONObject borders = payload == null ? null : payload.optJSONObject("borders");
			String data = new JSONObject().put("type", "FeatureCollection").put("features", features).toString();
			String edgeData = new JSONObject().put("type", "FeatureCollection")
				.put("features", new JSONArray().put(border(borders, "solid")).put(border(borders, "dashed"))).toString();
			String labelData = new JSONObject().put("type", "FeatureCollection").put("features", labelFeatures).toString();
			GeoJsonSource source = (GeoJsonSource) style.getSource(sourceId);

			if (source == null) {
				style.addSource(new GeoJsonSource(sourceId, data));
				style.addSource(new GeoJsonSource(edgeId, edgeData));
				style.addSource(new GeoJsonSource(sourceId + "-l", labelData));

				// Under the route lines, and always under the first basemap label.
				FillLayer fill = new FillLayer(fillId, sourceId);
				fill.setProperties(
					PropertyFactory.fillColor(Expression.raw("[\"to-color\",[\"get\",\"fill\"]]")),
					PropertyFactory.fillOpacity(Expression.raw("[\"get\",\"op\"]")),
					PropertyFactory.fillAntialias(false));

				LineLayer line = new LineLayer(edgeId, edgeId);
				line.setFilter(Expression.raw("[\"==\",[\"get\",\"kind\"],\"solid\"]"));
				line.setProperties(
					PropertyFactory.lineJoin("round"),
					PropertyFactory.lineColor(Expression.raw("[\"to-color\",[\"get\",\"color\"]]")),
					PropertyFactory.lineWidth(1.6f),
					PropertyFactory.lineOpacity(0.7f));

				LineLayer dash = new LineLayer(edgeId + "-dash", edgeId);
				dash.setFilter(Expression.raw("[\"==\",[\"get\",\"kind\"],\"dashed\"]"));
				dash.setProperties(
					PropertyFactory.lineColor(Expression.raw("[\"to-color\",[\"get\",\"color\"]]")),
					PropertyFactory.lineWidth(1f),
					PropertyFactory.lineOpacity(0.55f),
					PropertyFactory.lineDasharray(new Float[] { 4f, 3f }));

				String below = style.getLayer(CASING) != null ? CASING : labelAnchor;

				addBelow(fill, below);
				addBelow(line, below);
				addBelow(dash, below);

				// The numbers: quiet, and only where a zone has room for one; above the basemap, under every marker.
				SymbolLayer labels = new SymbolLayer(labelId, sourceId + "-l");
				labels.setProperties(
					PropertyFactory.iconImage(Expression.raw("[\"get\",\"ic\"]")),
					PropertyFactory.iconAllowOverlap(true),
					PropertyFactory.iconIgnorePlacement(true));
				labels.setMinZoom((float) ZONE_ZOOM);
				addBelow(labels, lowestMarkerLayer());
			} else {
				source.setGeoJson(data);

				GeoJsonSource edgeSource = (GeoJsonSource) style.getSource(edgeId);
				GeoJsonSource labelSource = (GeoJsonSource) style.getSource(sourceId + "-l");

				if (edgeSource != null) {
					edgeSource.setGeoJson(edgeData);
				}

				if (labelSource != null) {
					labelSource.setGeoJson(labelData);
				}
			}

			zoneImages.put(id, images);
			pruneImages();
		} catch (JSONException | RuntimeException e) {
			dd("native map: layer " + id + " shapes not drawn: " + e.getMessage());
		}
	}

	private String lowestMarkerLayer() {
		for (Store store : ordered()) {
			if (style.getLayer(store.icons()) != null) {
				return store.icons();
			}
		}

		return null;
	}

	/** The stores from the bottom up: the scene first, then the layers in their rank (vehicles on top). */
	private List<Store> ordered() {
		List<Store> list = new ArrayList<>(stores.values());

		java.util.Collections.sort(list, (a, b) -> Integer.compare(a.rank, b.rank));

		return list;
	}

	private void applyMinZoom(Store store) {
		if (style == null) {
			return;
		}

		float min = (float) Math.max(0, store.minZoom);

		for (String id : new String[] { store.icons(), store.labels() }) {
			Layer layer = style.getLayer(id);

			if (layer != null) {
				layer.setMinZoom(min);
			}
		}
	}

	// ---- markers ----

	/** The source and the two symbol layers of a store, placed by rank (markers sit above everything else). */
	private void buildStore(Store store) {
		if (style == null || style.getLayer(store.icons()) != null) {
			return;
		}

		style.addSource(new GeoJsonSource(store.source(), "{\"type\":\"FeatureCollection\",\"features\":[]}"));

		SymbolLayer icons = new SymbolLayer(store.icons(), store.source());
		icons.setProperties(
			PropertyFactory.iconImage(Expression.raw("[\"get\",\"ic\"]")),
			PropertyFactory.iconAllowOverlap(true),
			PropertyFactory.iconIgnorePlacement(true),
			PropertyFactory.symbolSortKey(Expression.raw("[\"get\",\"z\"]")));

		// The name beside a marker: always (start, end, current), from zoom 14.2 (stops), short from 13 and full from 14.2 (sites).
		SymbolLayer labels = new SymbolLayer(store.labels(), store.source());
		labels.setProperties(
			PropertyFactory.iconImage(Expression.raw("[\"step\",[\"zoom\"],[\"get\",\"l0\"]," + SITE_ZOOM + ",[\"get\",\"l13\"]," + LABEL_ZOOM + ",[\"get\",\"l14\"]]")),
			PropertyFactory.iconAnchor(Expression.raw("[\"case\",[\"get\",\"left\"],\"right\",\"left\"]")),
			PropertyFactory.iconOffset(Expression.raw("[\"case\",[\"get\",\"left\"],[\"literal\",[-9,0]],[\"literal\",[9,0]]]")),
			PropertyFactory.iconAllowOverlap(true),
			PropertyFactory.iconIgnorePlacement(true),
			PropertyFactory.symbolSortKey(Expression.raw("[\"get\",\"z\"]")));

		// Above the next lower store, below the next higher one.
		String below = null;

		for (Store other : ordered()) {
			if (other != store && other.rank > store.rank && style.getLayer(other.icons()) != null) {
				below = other.icons();

				break;
			}
		}

		addBelow(icons, below);
		addBelow(labels, below);
		applyMinZoom(store);
	}

	private Store sceneStore() {
		Store store = stores.get("scene");

		if (store == null) {
			store = new Store("scene", false, 0);

			// The scene is the bottom store: a fresh map lists it first.
			LinkedHashMap<String, Store> copy = new LinkedHashMap<>(stores);

			stores.clear();
			stores.put("scene", store);
			stores.putAll(copy);
		}

		return store;
	}

	private static int rankOf(String kind) {
		switch (kind) {
			case "vehicle":
			case "estimate":
				return 3;
			case "knot":
				return 0;
			case "stop":
			case "shared":
				return 1;
			default:
				return 2;
		}
	}

	private String iconKey(String kind, String color, String label) {
		boolean labelled = "vehicle".equals(kind) || "estimate".equals(kind) || "platform".equals(kind) || "bike".equals(kind) || "dock".equals(kind) || "shared".equals(kind);

		return "dd-i|" + kind + "|" + color + "|" + (labelled ? label : "");
	}

	private String labelKey(String text, boolean strong, boolean muted) {
		String key = "dd-t|" + (strong ? "b" : muted ? "m" : "n") + "|" + text;

		if (!bitmaps.containsKey(key)) {
			bitmaps.put(key, paint.label(text, 1.05f, strong, muted));
		}

		return key;
	}

	/** The store's markers into its source: images first (drawn once per look), then the features. */
	private void syncStore(Store store) {
		if (!styleReady || style == null) {
			return;
		}

		buildStore(store);

		GeoJsonSource source = (GeoJsonSource) style.getSource(store.source());

		if (source == null) {
			return;
		}

		JSONArray features = new JSONArray();
		Set<String> images = new HashSet<>();

		store.byId.clear();

		try {
			for (int i = 0; i < store.markers.length(); i++) {
				JSONObject m = store.markers.optJSONObject(i);

				if (m == null) {
					continue;
				}

				String kind = m.optString("kind", "stop");
				String color = m.optString("color", "");
				String label = m.optString("label", "");
				String title = m.optString("title", "");
				boolean hasColor = !color.isEmpty();
				String icon = iconKey(kind, color, label);

				if (!bitmaps.containsKey(icon)) {
					bitmaps.put(icon, paint.marker(kind, MapPaint.color(color, paint.accent), hasColor, label));
				}

				addImage(icon, bitmaps.get(icon));
				images.add(icon);

				String l0 = NONE;
				String l13 = NONE;
				String l14 = NONE;

				switch (kind) {
					case "start":
					case "end":
					case "current":
						if (!title.isEmpty()) {
							l0 = l13 = l14 = labelKey(title, true, false);
						}
						break;
					case "parking":
					case "bike":
					case "dock":
						if (!label.isEmpty()) {
							l13 = labelKey(label, false, false);
						}

						if (!title.isEmpty()) {
							l14 = labelKey(title, false, false);
						}
						break;
					case "stop":
					case "poi":
						if (!title.isEmpty()) {
							l14 = labelKey(title, false, "#9e9e9e".equalsIgnoreCase(color));
						}
						break;
					default:
						break;
				}

				for (String key : new String[] { l0, l13, l14 }) {
					if (!NONE.equals(key)) {
						addImage(key, bitmaps.get(key));
						images.add(key);
					}
				}

				String id = m.optString("id", "");

				store.byId.put(id, m);
				features.put(new JSONObject()
					.put("type", "Feature")
					.put("properties", new JSONObject()
						.put("id", id)
						.put("st", store.id)
						.put("ic", icon)
						.put("z", rankOf(kind))
						.put("l0", l0)
						.put("l13", l13)
						.put("l14", l14)
						.put("left", m.optBoolean("left", false)))
					.put("geometry", new JSONObject().put("type", "Point").put("coordinates", new JSONArray().put(m.getDouble("lon")).put(m.getDouble("lat")))));
			}

			source.setGeoJson(new JSONObject().put("type", "FeatureCollection").put("features", features).toString());
		} catch (JSONException | RuntimeException e) {
			dd("native map: markers of " + store.id + " not drawn: " + e.getMessage());
		}

		store.images.clear();
		store.images.addAll(images);
		pruneImages();

		// A popup whose marker left the scene goes with it.
		if (store.id.equals("scene") && popup != null && popup.getVisibility() == View.VISIBLE && popup.getTag() instanceof String
			&& !store.byId.containsKey((String) popup.getTag())) {
			hidePopup();
		}
	}

	private void addImage(String key, Bitmap bitmap) {
		if (style == null || bitmap == null || styleImages.contains(key)) {
			return;
		}

		style.addImage(key, bitmap);
		styleImages.add(key);
	}

	/** Pictures nobody shows any more leave the style and the memory (stop names come and go with the view). */
	private void pruneImages() {
		// Keep a little: names of the last view are likely to come back on the next pan.
		if (bitmaps.size() < 600) {
			return;
		}

		Set<String> used = new HashSet<>();

		used.add(NONE);

		for (Store store : stores.values()) {
			used.addAll(store.images);
		}

		for (Set<String> zone : zoneImages.values()) {
			used.addAll(zone);
		}

		Iterator<Map.Entry<String, Bitmap>> it = bitmaps.entrySet().iterator();

		while (it.hasNext()) {
			Map.Entry<String, Bitmap> entry = it.next();

			if (!used.contains(entry.getKey())) {
				if (style != null && styleImages.remove(entry.getKey())) {
					style.removeImage(entry.getKey());
				}

				it.remove();
			}
		}
	}

	// ---- the scene ----

	private void setScene(JSONObject arg) {
		if (arg == null) {
			return;
		}

		// No lines said: only the markers moved, the way under them stays drawn (and in view).
		boolean sameWay = !arg.has("lines");

		if (sameWay && scene.has("lines")) {
			try {
				arg.put("lines", scene.opt("lines"));
			} catch (JSONException e) {
				// A name that is not null always goes in.
			}
		}

		scene = arg;

		Store store = sceneStore();

		store.markers = arg.optJSONArray("markers") == null ? new JSONArray() : arg.optJSONArray("markers");

		// A scene that asks for it (first showing) is fitted; with Auto-fit on, every update of the way is.
		boolean doFit = arg.optBoolean("fit", false) || (autoFit && !sameWay);

		if (styleReady) {
			syncStore(store);

			if (!sameWay) {
				drawLines();
			}

			if (doFit) {
				fit();
			}
		} else {
			wantFit = wantFit || doFit;
		}

		placePopup();
	}

	private void fit() {
		if (map == null) {
			return;
		}

		if (mapView == null || mapView.getWidth() == 0 || mapView.getHeight() == 0) {
			wantFit = true;

			return;
		}

		double south = 90;
		double north = -90;
		double west = 180;
		double east = -180;
		int count = 0;
		JSONArray lines = scene.optJSONArray("lines");
		JSONArray markers = scene.optJSONArray("markers");

		for (int i = 0; lines != null && i < lines.length(); i++) {
			JSONArray points = lines.optJSONObject(i) == null ? null : lines.optJSONObject(i).optJSONArray("points");

			for (int j = 0; points != null && j < points.length(); j++) {
				JSONArray pt = points.optJSONArray(j);

				if (pt != null && pt.length() == 2) {
					double lat = pt.optDouble(0);
					double lon = pt.optDouble(1);

					south = Math.min(south, lat);
					north = Math.max(north, lat);
					west = Math.min(west, lon);
					east = Math.max(east, lon);
					count++;
				}
			}
		}

		for (int i = 0; markers != null && i < markers.length(); i++) {
			JSONObject m = markers.optJSONObject(i);

			if (m != null && m.has("lat") && m.has("lon")) {
				double lat = m.optDouble("lat");
				double lon = m.optDouble("lon");

				south = Math.min(south, lat);
				north = Math.max(north, lat);
				west = Math.min(west, lon);
				east = Math.max(east, lon);
				count++;
			}
		}

		if (count == 0) {
			return;
		}

		if (south == north && west == east) {
			map.moveCamera(CameraUpdateFactory.newLatLngZoom(new LatLng(south, west), 16));

			return;
		}

		int pad = Math.round(48 * getResources().getDisplayMetrics().density);
		CameraPosition position = map.getCameraForLatLngBounds(LatLngBounds.from(north, east, south, west), new int[] { pad, pad, pad, pad });

		if (position == null) {
			return;
		}

		map.moveCamera(CameraUpdateFactory.newCameraPosition(
			new CameraPosition.Builder(position).zoom(Math.min(position.zoom, 17)).build()));
	}

	private void focus(String markerId) {
		if (markerId == null || map == null) {
			return;
		}

		Store store = stores.get("scene");
		JSONObject m = store == null ? null : store.byId.get(markerId);
		boolean inScene = m != null;

		if (m == null) {
			for (Store other : stores.values()) {
				if (m == null) {
					m = other.byId.get(markerId);
				}
			}
		}

		if (m == null) {
			return;
		}

		LatLng at = new LatLng(m.optDouble("lat"), m.optDouble("lon"));

		move(CameraUpdateFactory.newLatLngZoom(at, Math.max(map.getCameraPosition().zoom, 16)), 350);

		// A layer's marker is chosen, not described: the app shows what can be done with it.
		if (inScene) {
			showPopup(markerId, m);
		}
	}

	/** A move of the app's own: it glides, or is made at once while animations are off. */
	private void move(CameraUpdate update, int milliseconds) {
		if (paint.motion) {
			map.easeCamera(update, milliseconds);
		} else {
			map.moveCamera(update);
		}
	}

	private void setMode(JSONObject arg) {
		if (arg == null) {
			return;
		}

		explore = arg.optBoolean("explore", false);
		pick = arg.optBoolean("pick", false);

		if (explore || pick) {
			setAuto(false);
		}

		JSONObject center = arg.optJSONObject("center");

		if (center != null) {
			// The view asked for stands: a fit of the scene still waiting for the style must not undo it.
			wantFit = false;
			start = new CameraPosition.Builder().target(new LatLng(center.optDouble("lat"), center.optDouble("lon"))).zoom(center.optDouble("zoom", 15)).build();

			if (map != null) {
				map.moveCamera(CameraUpdateFactory.newCameraPosition(start));
			}
		}

		reportView();
	}

	/** The visible area, reported after every move so the app can load what is in it. */
	private void reportView() {
		if (map == null || destroyed) {
			return;
		}

		try {
			LatLngBounds b = map.getProjection().getVisibleRegion().latLngBounds;
			CameraPosition c = map.getCameraPosition();

			send("view:" + new JSONObject()
				.put("s", b.getLatSouth())
				.put("w", b.getLonWest())
				.put("n", b.getLatNorth())
				.put("e", b.getLonEast())
				.put("z", c.zoom)
				.put("lat", c.target.getLatitude())
				.put("lon", c.target.getLongitude()));
		} catch (JSONException | RuntimeException e) {
			dd("native map: view not reported: " + e.getMessage());
		}
	}

	// ---- the layer panel ----

	private void setRows(JSONObject arg) {
		List<MapControls.Row> rows = new ArrayList<>();
		Map<String, Boolean> state = new LinkedHashMap<>();
		String title = "";

		if (arg != null) {
			title = arg.optString("label", "");

			JSONArray list = arg.optJSONArray("rows");

			for (int i = 0; list != null && i < list.length(); i++) {
				JSONObject row = list.optJSONObject(i);

				if (row != null) {
					rows.add(new MapControls.Row(row.optString("id"), row.optString("label"), row.optBoolean("link", false)));
				}
			}

			JSONObject states = arg.optJSONObject("state");

			if (states != null) {
				Iterator<String> keys = states.keys();

				while (keys.hasNext()) {
					String key = keys.next();

					state.put(key, states.optBoolean(key, false));
				}
			}
		}

		if (controls != null) {
			controls.setRows(title, rows, state);
		}
	}

	/** Every change posts all rows, so the app stays stateless; a link row posts its own id as well. */
	private void postLayers(String linkId) {
		try {
			JSONObject state = new JSONObject();

			for (Map.Entry<String, Boolean> entry : controls.state().entrySet()) {
				state.put(entry.getKey(), entry.getValue().booleanValue());
			}

			if (linkId != null) {
				state.put(linkId, true);
			}

			send("layers:" + state);
		} catch (JSONException e) {
			dd("native map: layer states not sent: " + e.getMessage());
		}
	}

	// ---- taps and popups ----

	private boolean onMapClick(LatLng point) {
		if (map == null || style == null) {
			return false;
		}

		PointF at = map.getProjection().toScreenLocation(point);
		float slop = 18 * getResources().getDisplayMetrics().density;
		List<String> ids = new ArrayList<>();

		for (Store store : stores.values()) {
			if (style.getLayer(store.icons()) != null) {
				ids.add(store.icons());
			}
		}

		Feature best = null;
		double bestDistance = Double.MAX_VALUE;
		int bestZ = -1;

		if (!ids.isEmpty()) {
			List<Feature> hits = map.queryRenderedFeatures(new RectF(at.x - slop, at.y - slop, at.x + slop, at.y + slop), ids.toArray(new String[0]));

			for (Feature f : hits) {
				if (!(f.geometry() instanceof Point)) {
					continue;
				}

				Point p = (Point) f.geometry();
				PointF screen = map.getProjection().toScreenLocation(new LatLng(p.latitude(), p.longitude()));
				double d = Math.hypot(screen.x - at.x, screen.y - at.y);
				int z = f.hasProperty("z") ? f.getNumberProperty("z").intValue() : 0;

				// The nearest marker wins; at the same spot, the one drawn on top.
				if (d < bestDistance - 2 || (Math.abs(d - bestDistance) <= 2 && z > bestZ)) {
					best = f;
					bestDistance = d;
					bestZ = z;
				}
			}
		}

		controls.closePopups();

		if (best != null && best.hasProperty("id") && best.hasProperty("st")) {
			String id = best.getStringProperty("id");
			Store store = stores.get(best.getStringProperty("st"));

			if (store != null && store.interactive) {
				// Layer markers are chosen, not described: the app shows the actions.
				hidePopup();
				send("tap:" + id);

				return true;
			}

			if (store != null && store.byId.containsKey(id)) {
				showPopup(id, store.byId.get(id));
				send("point:" + point.getLatitude() + "," + point.getLongitude());

				return true;
			}
		}

		hidePopup();

		send("point:" + point.getLatitude() + "," + point.getLongitude());

		return true;
	}

	private void buildPopup() {
		popup = new LinearLayout(getContext());
		popup.setOrientation(LinearLayout.VERTICAL);
		popup.setVisibility(View.GONE);
		popup.setElevation(4 * getResources().getDisplayMetrics().density);

		int padH = Math.round(12 * getResources().getDisplayMetrics().density);
		int padV = Math.round(8 * getResources().getDisplayMetrics().density);

		popup.setPadding(padH, padV, padH, padV);
		popupTitle = new TextView(getContext());
		popupSubtitle = new TextView(getContext());
		popupTitle.setMaxWidth(Math.round(236 * getResources().getDisplayMetrics().density));
		popupSubtitle.setMaxWidth(Math.round(236 * getResources().getDisplayMetrics().density));
		popup.addView(popupTitle);
		popup.addView(popupSubtitle);
		addView(popup, new LayoutParams(ViewGroup.LayoutParams.WRAP_CONTENT, ViewGroup.LayoutParams.WRAP_CONTENT, Gravity.TOP | Gravity.START));
		popup.addOnLayoutChangeListener((v, l, t, r, b, ol, ot, or, ob) -> placePopup());
		restylePopup();
	}

	private void restylePopup() {
		if (popup == null || paint == null) {
			return;
		}

		android.graphics.drawable.GradientDrawable card = new android.graphics.drawable.GradientDrawable();

		card.setColor(paint.surface);
		card.setStroke(Math.max(1, Math.round(getResources().getDisplayMetrics().density)), paint.outline);
		card.setCornerRadius(6 * getResources().getDisplayMetrics().density);
		popup.setBackground(card);
		popupTitle.setTextColor(paint.ink);
		popupTitle.setTypeface(paint.bold());
		popupTitle.setTextSize(TypedValue.COMPLEX_UNIT_DIP, paint.rem(1.05f));
		popupSubtitle.setTextColor(paint.inkMuted);
		popupSubtitle.setTypeface(paint.regular());
		popupSubtitle.setTextSize(TypedValue.COMPLEX_UNIT_DIP, paint.rem(1f));
	}

	private void showPopup(String id, JSONObject m) {
		String title = m.optString("title", "");
		String subtitle = m.optString("subtitle", "");

		if (title.isEmpty() && "vehicle".equals(m.optString("kind"))) {
			title = m.optString("label", "");
		}

		if (title.isEmpty() && subtitle.isEmpty()) {
			hidePopup();

			return;
		}

		popupTitle.setText(title);
		popupTitle.setVisibility(title.isEmpty() ? View.GONE : View.VISIBLE);
		popupSubtitle.setText(subtitle);
		popupSubtitle.setVisibility(subtitle.isEmpty() ? View.GONE : View.VISIBLE);
		popupAt = new LatLng(m.optDouble("lat"), m.optDouble("lon"));
		popup.setTag(id);
		popup.setVisibility(View.VISIBLE);
		popup.setContentDescription(title + (subtitle.isEmpty() ? "" : ", " + subtitle));
		placePopup();
		reportOver();
	}

	private void hidePopup() {
		if (popup != null) {
			popup.setVisibility(View.GONE);
			popup.setTag(null);
		}

		popupAt = null;
		reportOver();
	}

	/** The layer panel, the sources or a popup are open: what the app lays over the map steps back. */
	private void reportOver() {
		boolean now = panelOpen || popupAt != null;

		if (now != over) {
			over = now;
			send("over:" + now);
		}
	}

	/** The popup stands above its marker, below it where the map ends, and moves with the map. */
	private void placePopup() {
		if (popup == null || popupAt == null || map == null || popup.getVisibility() != View.VISIBLE) {
			return;
		}

		PointF at = map.getProjection().toScreenLocation(popupAt);
		float gap = 16 * getResources().getDisplayMetrics().density;
		float left = at.x - popup.getWidth() / 2f;
		float top = at.y - gap - popup.getHeight();

		// Whole as long as its marker is on the map.
		if (at.x >= 0 && at.x <= getWidth()) {
			left = Math.max(gap / 2, Math.min(left, getWidth() - gap / 2 - popup.getWidth()));
		}

		if (at.y >= 0 && top < 0) {
			top = at.y + gap;
		}

		popup.setTranslationX(left);
		popup.setTranslationY(top);
	}
}
