package org.ddjourneys.map;

import android.content.Context;
import android.graphics.Bitmap;
import android.graphics.Canvas;
import android.graphics.Color;
import android.graphics.DashPathEffect;
import android.graphics.Paint;
import android.graphics.Path;
import android.graphics.RectF;
import android.graphics.Typeface;
import android.util.DisplayMetrics;

import org.json.JSONObject;

/**
 * The look of the native map, ported from the web page: the theme colours, the basemap palette derived from
 * them, the app's fonts, and every marker and label drawn as a bitmap (sizes in CSS px of the page, which
 * are dp here). 1rem = 15 px times the text scale, as in the page.
 */
final class MapPaint {
	final boolean dark;
	final int bg;
	final int surface;
	final int raised;
	final int outline;
	final int ink;
	final int inkMuted;
	final int accent;
	final int accentSoft;
	final int ok;
	final String font;
	final float fontScale;
	/** Whether the map may animate (the app's switch and the system's). */
	final boolean motion;

	private final float density;
	private final int densityDpi;
	private final Typeface regular;
	private final Typeface bold;

	MapPaint(Context context, JSONObject theme) {
		JSONObject t = theme == null ? new JSONObject() : theme;

		dark = t.optBoolean("dark", false);
		bg = color(t.optString("bg"), dark ? 0xFF0B0F11 : 0xFFF2F4F5);
		surface = color(t.optString("surface"), dark ? 0xFF14191C : 0xFFFFFFFF);
		raised = color(t.optString("raised"), dark ? 0xFF1E2529 : 0xFFDFE6E9);
		outline = color(t.optString("outline"), dark ? 0xFF3A464C : 0xFFB4C1C7);
		ink = color(t.optString("ink"), dark ? 0xFFE8EEF0 : 0xFF0F1A1F);
		inkMuted = color(t.optString("inkMuted"), dark ? 0xFFA9B6BC : 0xFF4A5960);
		accent = color(t.optString("accent"), 0xFF0B6E8A);
		accentSoft = color(t.optString("accentSoft"), dark ? 0xFF15343F : 0xFFD3E9F0);
		ok = color(t.optString("ok"), 0xFF2E7D32);
		font = t.optString("font", "opensans");
		fontScale = (float) Math.max(0.5, Math.min(3, t.optDouble("fontScale", 1)));
		motion = t.optBoolean("motion", true);

		DisplayMetrics metrics = context.getResources().getDisplayMetrics();

		density = metrics.density;
		densityDpi = metrics.densityDpi;
		regular = typeface(context, font, false);
		bold = typeface(context, font, true);
	}

	// ---- colours ----

	static int color(String text, int fallback) {
		if (text == null || text.isEmpty()) {
			return fallback;
		}

		try {
			String value = text.trim();

			// #rgb (the page accepts it) is widened to #rrggbb for the platform parser.
			if (value.length() == 4 && value.charAt(0) == '#') {
				value = "#" + value.charAt(1) + value.charAt(1) + value.charAt(2) + value.charAt(2) + value.charAt(3) + value.charAt(3);
			}

			return Color.parseColor(value);
		} catch (RuntimeException e) {
			return fallback;
		}
	}

	static int mix(int a, int b, double t) {
		int r = (int) Math.round(Color.red(a) + (Color.red(b) - Color.red(a)) * t);
		int g = (int) Math.round(Color.green(a) + (Color.green(b) - Color.green(a)) * t);
		int bl = (int) Math.round(Color.blue(a) + (Color.blue(b) - Color.blue(a)) * t);

		return Color.rgb(r, g, bl);
	}

	static int alpha(int color, double share) {
		return Color.argb((int) Math.round(255 * share), Color.red(color), Color.green(color), Color.blue(color));
	}

	private static double channel(int v) {
		double c = v / 255.0;

		return c <= 0.03928 ? c / 12.92 : Math.pow((c + 0.055) / 1.055, 2.4);
	}

	private static double luminance(int color) {
		return 0.2126 * channel(Color.red(color)) + 0.7152 * channel(Color.green(color)) + 0.0722 * channel(Color.blue(color));
	}

	private static double contrast(int a, int b) {
		double la = luminance(a);
		double lb = luminance(b);

		return (Math.max(la, lb) + 0.05) / (Math.min(la, lb) + 0.05);
	}

	/** WCAG contrast: text on a coloured pill is black or white, whichever reads better on that colour. */
	static int readableInk(int background) {
		return contrast(background, Color.WHITE) >= contrast(background, 0xFF0B0B0B) ? Color.WHITE : 0xFF0B0B0B;
	}

	static String hex(int color) {
		return String.format("#%06x", color & 0xFFFFFF);
	}

	// ---- the basemap palette (the page's palette(t)) ----

	int water() {
		return mix(bg, accent, dark ? 0.30 : 0.26);
	}

	int landAlt() {
		return mix(bg, surface, dark ? 0.7 : 0.55);
	}

	int waterLabel() {
		return mix(water(), ink, 0.6);
	}

	int park() {
		return mix(bg, ok, dark ? 0.20 : 0.24);
	}

	int building() {
		return mix(bg, outline, dark ? 0.24 : 0.20);
	}

	int buildingEdge() {
		return mix(bg, outline, dark ? 0.40 : 0.34);
	}

	int roadMinor() {
		return dark ? raised : surface;
	}

	int roadMajor() {
		return dark ? mix(raised, ink, 0.22) : mix(surface, accent, 0.10);
	}

	int casing() {
		return mix(bg, outline, dark ? 0.55 : 0.45);
	}

	int rail() {
		return mix(bg, inkMuted, 0.65);
	}

	int boundary() {
		return mix(bg, outline, 0.9);
	}

	/** The halo under route lines (the page's caseColor). */
	int routeCasing() {
		return dark ? Color.argb(166, 0, 0, 0) : Color.argb(230, 255, 255, 255);
	}

	// ---- type ----

	private static Typeface typeface(Context context, String id, boolean strong) {
		String file;

		if ("intertight".equals(id)) {
			file = strong ? "InterTight-SemiBold.ttf" : "InterTight-Regular.ttf";
		} else if ("system".equals(id)) {
			file = null;
		} else {
			file = strong ? "OpenSans-Semibold.ttf" : "OpenSans-Regular.ttf";
		}

		if (file != null) {
			// MAUI puts its fonts at the asset root; the map page's copies are the second place to look.
			String[] places = { file, "wwwroot/fonts/" + file };

			for (String place : places) {
				try {
					return Typeface.createFromAsset(context.getAssets(), place);
				} catch (RuntimeException e) {
					// Next place.
				}
			}
		}

		return strong ? Typeface.create("sans-serif-medium", Typeface.NORMAL) : Typeface.create("sans-serif", Typeface.NORMAL);
	}

	Typeface regular() {
		return regular;
	}

	Typeface bold() {
		return bold;
	}

	/** CSS px (dp) to device pixels. */
	float px(float dp) {
		return dp * density;
	}

	/** 1rem of the page: 15 px times the text scale. */
	float rem(float value) {
		return 15f * fontScale * value;
	}

	private Bitmap bitmap(float widthDp, float heightDp) {
		int w = Math.max(1, (int) Math.ceil(px(widthDp)));
		int h = Math.max(1, (int) Math.ceil(px(heightDp)));
		Bitmap b = Bitmap.createBitmap(w, h, Bitmap.Config.ARGB_8888);

		// The map reads the density to know the image's pixel ratio: drawn in dp, shown in dp.
		b.setDensity(densityDpi);

		return b;
	}

	private Paint fill(int color) {
		Paint p = new Paint(Paint.ANTI_ALIAS_FLAG);

		p.setStyle(Paint.Style.FILL);
		p.setColor(color);

		return p;
	}

	private Paint stroke(int color, float widthDp) {
		Paint p = new Paint(Paint.ANTI_ALIAS_FLAG);

		p.setStyle(Paint.Style.STROKE);
		p.setStrokeWidth(px(widthDp));
		p.setColor(color);

		return p;
	}

	/** A soft drop shadow around a circle (the page's box-shadow 0 1px 4px). */
	private void shadow(Canvas c, float cx, float cy, float radiusDp, float blurDp, int color) {
		Paint p = fill(color);

		p.setMaskFilter(new android.graphics.BlurMaskFilter(px(blurDp), android.graphics.BlurMaskFilter.Blur.NORMAL));
		c.drawCircle(cx, cy + px(1), px(radiusDp), p);
	}

	/** A 1x1 transparent image: the label layer's "nothing at this zoom". */
	Bitmap none() {
		return bitmap(1 / density, 1 / density);
	}

	// ---- markers (the page's CSS, ported) ----

	Bitmap marker(String kind, int color, boolean hasColor, String label) {
		switch (kind) {
			case "vehicle":
				return vehicle(label, hasColor ? color : accent, false);
			case "estimate":
				return vehicle(label, hasColor ? color : accent, true);
			case "parking":
				return parking(hasColor ? color : accent);
			case "platform":
				return platform(label, hasColor ? color : accent);
			case "bike":
			case "dock":
				return bike("dock".equals(kind), color, hasColor, label);
			case "shared":
				return shared(hasColor ? color : 0xFF607D8B, "s".equals(label));
			case "knot":
				return ring(8, 2, alpha(surface, 0.9), alpha(outline, 0.9), 0, 0, 0);
			case "start":
				return disc(20, accent);
			case "end":
				return disc(20, ink);
			case "current":
				return ring(18, 5, surface, hasColor ? color : accent, 4, alpha(accent, 0.28), 0);
			case "me":
				return ring(16, 3, accent, surface, 6, alpha(accent, 0.28), 0);
			case "poi":
				return poi();
			default:
				return ring(12, 3, surface, hasColor ? color : accent, 1, surface, 0);
		}
	}

	/** A circle of this outer size: fill, border, and a ring around it (box-shadow 0 0 0 Npx). */
	private Bitmap ring(float sizeDp, float borderDp, int fillColor, int borderColor, float haloDp, int haloColor, int unused) {
		float total = sizeDp + 2 * haloDp + 2;
		Bitmap b = bitmap(total, total);
		Canvas c = new Canvas(b);
		float cx = b.getWidth() / 2f;
		float cy = b.getHeight() / 2f;

		if (haloDp > 0) {
			c.drawCircle(cx, cy, px(sizeDp / 2 + haloDp), fill(haloColor));
		}

		c.drawCircle(cx, cy, px(sizeDp / 2), fill(borderColor));
		c.drawCircle(cx, cy, px(sizeDp / 2 - borderDp), fill(fillColor));

		return b;
	}

	/** Start and end: a filled disc in a surface ring, outlined, with a soft shadow. */
	private Bitmap disc(float sizeDp, int fillColor) {
		float total = sizeDp + 10;
		Bitmap b = bitmap(total, total);
		Canvas c = new Canvas(b);
		float cx = b.getWidth() / 2f;
		float cy = b.getHeight() / 2f;

		shadow(c, cx, cy, sizeDp / 2, 2, Color.argb(90, 0, 0, 0));
		c.drawCircle(cx, cy, px(sizeDp / 2 + 1), fill(outline));
		c.drawCircle(cx, cy, px(sizeDp / 2), fill(surface));
		c.drawCircle(cx, cy, px(sizeDp / 2 - 3), fill(fillColor));

		return b;
	}

	private Bitmap poi() {
		float total = 22;
		Bitmap b = bitmap(total, total);
		Canvas c = new Canvas(b);
		float cx = b.getWidth() / 2f;
		float cy = b.getHeight() / 2f;

		c.save();
		c.rotate(45, cx, cy);
		float h = px(6);
		c.drawRect(cx - h - px(1), cy - h - px(1), cx + h + px(1), cy + h + px(1), fill(outline));
		c.drawRect(cx - h, cy - h, cx + h, cy + h, fill(surface));
		c.drawRect(cx - h + px(2), cy - h + px(2), cx + h - px(2), cy + h - px(2), fill(accent));
		c.restore();

		return b;
	}

	private Bitmap parking(int border) {
		float size = 18;
		float total = size + 4;
		Bitmap b = bitmap(total, total);
		Canvas c = new Canvas(b);
		RectF outer = new RectF(px(1), px(1), px(total - 1), px(total - 1));
		RectF box = new RectF(px(2), px(2), px(total - 2), px(total - 2));

		c.drawRoundRect(outer, px(6), px(6), fill(surface));
		c.drawRoundRect(box, px(5), px(5), fill(border));
		box.inset(px(2), px(2));
		c.drawRoundRect(box, px(3), px(3), fill(surface));

		Paint text = text(bold, rem(0.7f), ink);

		text.setTextAlign(Paint.Align.CENTER);
		c.drawText("P", b.getWidth() / 2f, b.getHeight() / 2f - (text.ascent() + text.descent()) / 2f, text);

		return b;
	}

	/** A platform, track or pier: the small sign with its number. */
	private Bitmap platform(String label, int border) {
		String value = label == null ? "" : label;
		Paint text = text(bold, rem(0.9f), ink);
		float h = rem(1.55f);
		float w = Math.max(h, text.measureText(value) / density + rem(0.6f) + 4);
		float margin = 4;
		Bitmap b = bitmap(w + 2 * margin, h + 2 * margin);
		Canvas c = new Canvas(b);
		RectF box = new RectF(px(margin), px(margin), px(margin + w), px(margin + h));
		RectF rim = new RectF(box);

		rim.inset(px(-1), px(-1));

		Paint shade = fill(Color.argb(102, 0, 0, 0));
		shade.setMaskFilter(new android.graphics.BlurMaskFilter(px(2), android.graphics.BlurMaskFilter.Blur.NORMAL));
		c.drawRoundRect(new RectF(rim.left, rim.top + px(1), rim.right, rim.bottom + px(1)), px(6), px(6), shade);
		c.drawRoundRect(rim, px(6), px(6), fill(surface));
		c.drawRoundRect(box, px(5), px(5), fill(border));
		box.inset(px(2), px(2));
		c.drawRoundRect(box, px(3), px(3), fill(surface));
		text.setTextAlign(Paint.Align.CENTER);
		c.drawText(value, box.centerX(), box.centerY() - (text.ascent() + text.descent()) / 2f, text);

		return b;
	}

	private void bikeGlyph(Canvas c, float left, float top, float sizeDp, int color, boolean scooter) {
		float k = sizeDp / 24f;
		Paint p = stroke(color, 2.2f * k * (scooter ? 1 : 1));

		p.setStrokeCap(Paint.Cap.ROUND);
		p.setStrokeJoin(Paint.Join.ROUND);

		if (scooter) {
			c.drawCircle(left + px(5.5f * k), top + px(18 * k), px(2.6f * k), p);
			c.drawCircle(left + px(18.5f * k), top + px(18 * k), px(2.6f * k), p);
			Path path = new Path();
			path.moveTo(left + px(8 * k), top + px(18 * k));
			path.rLineTo(px(8 * k), 0);
			path.moveTo(left + px(15 * k), top + px(5 * k));
			path.rLineTo(px(3 * k), 0);
			path.rLineTo(px(2 * k), px(13 * k));
			c.drawPath(path, p);
		} else {
			c.drawCircle(left + px(6 * k), top + px(17 * k), px(3.6f * k), p);
			c.drawCircle(left + px(18 * k), top + px(17 * k), px(3.6f * k), p);
			Path path = new Path();
			path.moveTo(left + px(6.5f * k), top + px(17 * k));
			path.rLineTo(px(3.5f * k), px(-7 * k));
			path.rLineTo(px(5 * k), 0);
			path.rLineTo(px(3 * k), px(7 * k));
			path.moveTo(left + px(9.5f * k), top + px(12 * k));
			path.rLineTo(px(6 * k), 0);
			c.drawPath(path, p);
		}
	}

	/** A bike station: dashed ring (virtual) or solid square (MOBIpunkt), the glyph, and a count badge. */
	private Bitmap bike(boolean dock, int color, boolean hasColor, String label) {
		float size = dock ? 20 : 18;
		float total = size + 22;
		Bitmap b = bitmap(total, total);
		Canvas c = new Canvas(b);
		float cx = b.getWidth() / 2f;
		float cy = b.getHeight() / 2f;
		int ringColor = hasColor ? color : accent;
		float half = px(size / 2);

		if (dock) {
			RectF box = new RectF(cx - half, cy - half, cx + half, cy + half);
			c.drawRoundRect(new RectF(box.left - px(1), box.top - px(1), box.right + px(1), box.bottom + px(1)), px(7), px(7), fill(surface));
			c.drawRoundRect(box, px(6), px(6), fill(surface));
			Paint border = stroke(ringColor, 2.5f);
			RectF inner = new RectF(box);
			inner.inset(px(1.25f), px(1.25f));
			c.drawRoundRect(inner, px(5), px(5), border);
			bikeGlyph(c, cx - px(6.5f), cy - px(6.5f), 13, ink, false);
		} else {
			c.drawCircle(cx, cy, half + px(1), fill(surface));
			Paint border = stroke(ringColor, 2);
			border.setPathEffect(new DashPathEffect(new float[] { px(3), px(2) }, 0));
			c.drawCircle(cx, cy, half - px(1), border);
			bikeGlyph(c, cx - px(6), cy - px(6), 12, ink, false);
		}

		int count = 0;

		try {
			count = Integer.parseInt(label == null ? "" : label.trim());
		} catch (NumberFormatException e) {
			count = 0;
		}

		if (count > 0) {
			String text = count > 99 ? "99+" : String.valueOf(count);
			int badgeColor = hasColor ? color : 0xFF607D8B;
			Paint tp = text(bold, rem(0.62f), readableInk(badgeColor));
			float w = Math.max(px(15), tp.measureText(text) + px(6));
			float h = px(15);
			float right = cx + half + px(9);
			float top = cy - half - px(9);
			RectF badge = new RectF(right - w, top, right, top + h);

			c.drawRoundRect(new RectF(badge.left - px(1), badge.top - px(1), badge.right + px(1), badge.bottom + px(1)), px(8), px(8), fill(surface));
			c.drawRoundRect(badge, px(7.5f), px(7.5f), fill(badgeColor));
			tp.setTextAlign(Paint.Align.CENTER);
			c.drawText(text, badge.centerX(), badge.centerY() - (tp.ascent() + tp.descent()) / 2f, tp);
		}

		return b;
	}

	private Bitmap shared(int color, boolean scooter) {
		float size = 15;
		float total = size + 6;
		Bitmap b = bitmap(total, total);
		Canvas c = new Canvas(b);
		float cx = b.getWidth() / 2f;
		float cy = b.getHeight() / 2f;

		shadow(c, cx, cy, size / 2, 1.5f, Color.argb(77, 0, 0, 0));
		c.drawCircle(cx, cy, px(size / 2 + 1), fill(Color.argb(90, 0, 0, 0)));
		c.drawCircle(cx, cy, px(size / 2), fill(Color.WHITE));
		c.drawCircle(cx, cy, px(size / 2 - 1.5f), fill(color));
		bikeGlyph(c, cx - px(5.5f), cy - px(5.5f), 11, readableInk(color), scooter);

		return b;
	}

	/** A vehicle: a pill with its line, framed and lifted off the map. Filled where it reported itself, hollow where its times place it. */
	private Bitmap vehicle(String label, int color, boolean hollow) {
		String text = label == null ? "" : label;
		Paint tp = text(bold, rem(1.05f), hollow ? ink : readableInk(color));
		float h = rem(1.8f);
		float w = Math.max(rem(2.4f), tp.measureText(text) / density + rem(1f));
		float margin = 5;
		Bitmap b = bitmap(w + 2 * margin, h + 2 * margin);
		Canvas c = new Canvas(b);
		RectF pill = new RectF(px(margin), px(margin), px(margin + w), px(margin + h));
		float r = px(6);

		Paint shade = fill(Color.argb(128, 0, 0, 0));
		shade.setMaskFilter(new android.graphics.BlurMaskFilter(px(2.5f), android.graphics.BlurMaskFilter.Blur.NORMAL));
		c.drawRoundRect(new RectF(pill.left, pill.top + px(1), pill.right, pill.bottom + px(1)), r, r, shade);
		c.drawRoundRect(new RectF(pill.left - px(1), pill.top - px(1), pill.right + px(1), pill.bottom + px(1)), r + px(1), r + px(1), fill(hollow ? surface : Color.argb(102, 0, 0, 0)));
		c.drawRoundRect(pill, r, r, fill(hollow ? color : surface));
		RectF inner = new RectF(pill);
		inner.inset(px(2), px(2));
		c.drawRoundRect(inner, r - px(2), r - px(2), fill(hollow ? surface : color));
		tp.setTextAlign(Paint.Align.CENTER);
		c.drawText(text, pill.centerX(), pill.centerY() - (tp.ascent() + tp.descent()) / 2f, tp);

		return b;
	}

	// ---- text ----

	private Paint text(Typeface face, float sizeDp, int color) {
		Paint p = new Paint(Paint.ANTI_ALIAS_FLAG | Paint.SUBPIXEL_TEXT_FLAG);

		p.setTypeface(face);
		p.setTextSize(px(sizeDp));
		p.setColor(color);

		return p;
	}

	/**
	 * A name beside a marker (or a zone number): the text in the app's font with a halo in the page colour,
	 * so it reads on any basemap. Strong = the bold names of start, end and the current stop; muted = a stop
	 * already passed.
	 */
	Bitmap label(String value, float sizeRem, boolean strong, boolean muted) {
		String text = value == null ? "" : value;
		Paint tp = text(strong ? bold : (muted ? regular : bold), rem(sizeRem), muted ? inkMuted : ink);

		if (strong) {
			tp.setFakeBoldText(true);
		}

		Paint.FontMetrics fm = tp.getFontMetrics();
		float halo = 2.5f;
		float w = tp.measureText(text) / density + 2 * halo + 2;
		float h = (fm.descent - fm.ascent) / density + 2 * halo;
		Bitmap b = bitmap(w, h);
		Canvas c = new Canvas(b);
		float x = px(halo + 1);
		float y = px(halo) - fm.ascent;

		Paint haloPaint = new Paint(tp);
		haloPaint.setStyle(Paint.Style.STROKE);
		haloPaint.setStrokeWidth(px(3));
		haloPaint.setStrokeJoin(Paint.Join.ROUND);
		haloPaint.setColor(bg);
		c.drawText(text, x, y, haloPaint);
		c.drawText(text, x, y, tp);

		return b;
	}
}
