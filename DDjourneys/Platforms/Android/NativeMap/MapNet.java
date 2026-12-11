package org.ddjourneys.map;

import android.content.Context;
import android.os.Handler;
import android.os.Looper;

import java.io.IOException;
import java.util.concurrent.CopyOnWriteArrayList;
import java.util.concurrent.TimeUnit;

import okhttp3.Interceptor;
import okhttp3.OkHttpClient;
import okhttp3.Request;
import okhttp3.Response;

import org.maplibre.android.MapLibre;
import org.maplibre.android.module.http.HttpRequestUtil;

/**
 * The one network set-up of the native map (process wide, made once): MapLibre is started, and every
 * request goes through one OkHttp client that names the app (the OSM and OpenFreeMap usage policies ask
 * for a unique User-Agent) and puts the user's CARTO key on every CARTO request (style, tiles, glyphs,
 * sprites) - the same rule as the web page's transformRequest. A 401/403 from CARTO is reported once per
 * key, so the map can fall back to the key-less style.
 */
final class MapNet {
	static final String CARTO_HOST = "basemaps.cartocdn.com";

	private static boolean started;
	private static volatile String key = "";
	private static volatile String rejected = "";
	private static final CopyOnWriteArrayList<Runnable> onRejected = new CopyOnWriteArrayList<>();

	private MapNet() {
	}

	static synchronized void start(Context context, String userAgent) {
		if (started) {
			return;
		}

		started = true;

		MapLibre.getInstance(context.getApplicationContext());

		final String agent = userAgent == null || userAgent.isEmpty() ? "DDjourneys" : userAgent;

		Interceptor interceptor = new Interceptor() {
			@Override
			public Response intercept(Chain chain) throws IOException {
				Request request = chain.request();
				String host = request.url().host();
				boolean carto = host.equals(CARTO_HOST) || host.endsWith("." + CARTO_HOST);
				String current = key;
				Request.Builder builder = request.newBuilder().header("User-Agent", agent);

				if (carto && !current.isEmpty() && request.url().queryParameter("key") == null) {
					builder.url(request.url().newBuilder().addQueryParameter("key", current).build());
				}

				Response response = chain.proceed(builder.build());

				if (carto && !current.isEmpty() && (response.code() == 401 || response.code() == 403) && !current.equals(rejected)) {
					rejected = current;

					Handler main = new Handler(Looper.getMainLooper());

					for (Runnable callback : onRejected) {
						main.post(callback);
					}
				}

				return response;
			}
		};

		OkHttpClient client = new OkHttpClient.Builder()
			.addInterceptor(interceptor)
			.connectTimeout(15, TimeUnit.SECONDS)
			.readTimeout(30, TimeUnit.SECONDS)
			.build();

		HttpRequestUtil.setOkHttpClient(client);
		HttpRequestUtil.setLogEnabled(false);
	}

	static void setKey(String value) {
		key = value == null ? "" : value.trim();
	}

	static String key() {
		return key;
	}

	/** The key CARTO refused (until another key is set). */
	static boolean isRejected() {
		String current = key;

		return !current.isEmpty() && current.equals(rejected);
	}

	static void addOnRejected(Runnable callback) {
		if (!onRejected.contains(callback)) {
			onRejected.add(callback);
		}
	}

	static void removeOnRejected(Runnable callback) {
		onRejected.remove(callback);
	}
}
