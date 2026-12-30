package org.ddjourneys.map;

/**
 * What the native map says to the app: the same messages the web map page sends
 * ("ready", "view:{...}", "tap:id", "point:lat,lon", "auto:true|false", "layers:{...}",
 * "open:url", "over:true|false", "keyrejected", "error:text", "log:text"), so one handler serves both maps.
 * Always called on the main thread.
 */
public interface DdMapListener {
	void onMessage(String message);
}
