package org.ddjourneys.map;

import android.content.Context;
import android.content.res.ColorStateList;
import android.graphics.Canvas;
import android.graphics.ColorFilter;
import android.graphics.Paint;
import android.graphics.Path;
import android.graphics.PixelFormat;
import android.graphics.drawable.ColorDrawable;
import android.graphics.drawable.Drawable;
import android.graphics.drawable.GradientDrawable;
import android.graphics.drawable.RippleDrawable;
import android.text.SpannableStringBuilder;
import android.text.Spanned;
import android.text.TextPaint;
import android.text.method.LinkMovementMethod;
import android.text.style.ClickableSpan;
import android.util.TypedValue;
import android.view.Gravity;
import android.view.View;
import android.view.ViewGroup;
import android.view.accessibility.AccessibilityNodeInfo;
import android.widget.FrameLayout;
import android.widget.LinearLayout;
import android.widget.ScrollView;
import android.widget.TextView;

import java.util.ArrayList;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;

/**
 * The map's own controls as native views, in the page's clothes: flat groups with an outline instead of a
 * shadow (zoom, fit now, layers) at the top right, Auto-fit at the bottom left, the collapsed attribution
 * ("i") at the bottom right, the offline note at the top left. Every colour comes from the theme.
 */
final class MapControls {
	interface Host {
		void zoom(boolean in);

		void fitNow();

		void toggleAuto();

		void layersChanged(String linkId);

		void panelOpen(boolean open);

		void open(String url);
	}

	/** One row of the layer panel: a switch, or a link that only announces its tap. */
	static final class Row {
		final String id;
		final String label;
		final boolean link;

		Row(String id, String label, boolean link) {
			this.id = id;
			this.label = label;
			this.link = link;
		}
	}

	/** An attribution part: plain text, or a link. */
	static final class Credit {
		final String text;
		final String url;

		Credit(String text, String url) {
			this.text = text;
			this.url = url;
		}
	}

	private final Context context;
	private final Host host;
	private final FrameLayout root;
	private MapPaint paint;

	private final LinearLayout column;
	private final LinearLayout zoomGroup;
	private final LinearLayout lower;
	private final LinearLayout attribution;
	private final LinearLayout fitGroup;
	private final LinearLayout layerGroup;
	private final View zoomIn;
	private final View zoomOut;
	private final View fitNow;
	private final View layerButton;
	private final View zoomDivider;
	private final LinearLayout panel;
	private final ScrollView panelScroll;
	private final LinearLayout autoButton;
	private final View autoDot;
	private final TextView autoText;
	private final TextView infoButton;
	private final TextView infoText;
	private final TextView note;

	private String autoLabel = "Auto-fit";
	private String fitLabel = "Fit";
	private String infoLabel = "Map data";
	private String zoomInLabel = "Zoom in";
	private String zoomOutLabel = "Zoom out";
	private String layerTitle = "";
	private boolean autoOn;
	private boolean panelOpen;
	private boolean panelAside;
	private boolean panelTight;
	private boolean panelPaired;
	private int panelRight;
	private List<Row> rows = new ArrayList<>();
	private final Map<String, Boolean> state = new LinkedHashMap<>();
	private List<Credit> credits = new ArrayList<>();

	MapControls(Context context, FrameLayout root, Host host) {
		this.context = context;
		this.root = root;
		this.host = host;

		column = new LinearLayout(context);
		column.setOrientation(LinearLayout.VERTICAL);
		column.setGravity(Gravity.END);

		zoomGroup = group();
		zoomIn = iconButton(Glyph.PLUS);
		zoomOut = iconButton(Glyph.MINUS);
		zoomDivider = new View(context);
		zoomGroup.addView(zoomIn);
		zoomGroup.addView(zoomDivider, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, 1));
		zoomGroup.addView(zoomOut);
		zoomIn.setOnClickListener(v -> host.zoom(true));
		zoomOut.setOnClickListener(v -> host.zoom(false));

		fitGroup = group();
		fitNow = iconButton(Glyph.FIT);
		fitGroup.addView(fitNow);
		fitNow.setOnClickListener(v -> host.fitNow());

		layerGroup = group();
		layerButton = iconButton(Glyph.LAYERS);
		layerGroup.addView(layerButton);
		layerGroup.setVisibility(View.GONE);
		layerButton.setOnClickListener(v -> setPanelOpen(!panelOpen));

		panel = new LinearLayout(context);
		panel.setOrientation(LinearLayout.VERTICAL);
		panel.setPadding(dp(4), dp(4), dp(4), dp(4));
		panelScroll = new ScrollView(context);
		panelScroll.addView(panel);
		panelScroll.setVisibility(View.GONE);
		panelScroll.setElevation(dp(6));

		lower = new LinearLayout(context);
		lower.setOrientation(LinearLayout.VERTICAL);
		lower.addView(fitGroup, groupParams(0));
		lower.addView(layerGroup, groupParams(10));

		column.addView(zoomGroup, groupParams(0));
		column.addView(lower, groupParams(10));

		column.addView(panelScroll, panelParams());

		FrameLayout.LayoutParams columnParams = new FrameLayout.LayoutParams(ViewGroup.LayoutParams.WRAP_CONTENT, ViewGroup.LayoutParams.WRAP_CONTENT, Gravity.TOP | Gravity.END);
		columnParams.setMargins(dp(10), dp(10), dp(10), dp(10));
		root.addView(column, columnParams);

		autoButton = new LinearLayout(context);
		autoButton.setOrientation(LinearLayout.HORIZONTAL);
		autoButton.setGravity(Gravity.CENTER_VERTICAL);
		autoButton.setPadding(dp(8), 0, dp(10), 0);
		autoButton.setMinimumHeight(dp(36));
		autoButton.setClickable(true);
		autoButton.setFocusable(true);
		autoDot = new View(context);
		autoText = new TextView(context);
		autoText.setSingleLine(true);
		LinearLayout.LayoutParams dotParams = new LinearLayout.LayoutParams(dp(10), dp(10));
		dotParams.rightMargin = dp(6);
		autoButton.addView(autoDot, dotParams);
		autoButton.addView(autoText);
		autoButton.setOnClickListener(v -> host.toggleAuto());

		FrameLayout.LayoutParams autoParams = new FrameLayout.LayoutParams(ViewGroup.LayoutParams.WRAP_CONTENT, ViewGroup.LayoutParams.WRAP_CONTENT, Gravity.BOTTOM | Gravity.START);
		autoParams.setMargins(dp(10), 0, 0, dp(10));
		root.addView(autoButton, autoParams);

		attribution = new LinearLayout(context);
		attribution.setOrientation(LinearLayout.VERTICAL);
		attribution.setGravity(Gravity.END);
		infoText = new TextView(context);
		infoText.setMovementMethod(LinkMovementMethod.getInstance());
		infoText.setVisibility(View.GONE);
		infoText.setPadding(dp(8), dp(4), dp(8), dp(4));
		infoButton = new TextView(context);
		infoButton.setText("i");
		infoButton.setGravity(Gravity.CENTER);
		infoButton.setTypeface(android.graphics.Typeface.create(android.graphics.Typeface.SERIF, android.graphics.Typeface.BOLD_ITALIC));
		infoButton.setTextSize(TypedValue.COMPLEX_UNIT_DIP, 13);
		infoButton.setOnClickListener(v -> setInfoOpen(infoText.getVisibility() != View.VISIBLE));
		LinearLayout.LayoutParams textParams = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WRAP_CONTENT, ViewGroup.LayoutParams.WRAP_CONTENT);
		textParams.bottomMargin = dp(6);
		attribution.addView(infoText, textParams);
		// A 22 px dot to see, a 44 px area to hit: the padding is transparent.
		infoButton.setPadding(dp(11), dp(11), dp(11), dp(11));
		attribution.addView(infoButton, new LinearLayout.LayoutParams(dp(44), dp(44)));

		FrameLayout.LayoutParams attributionParams = new FrameLayout.LayoutParams(ViewGroup.LayoutParams.WRAP_CONTENT, ViewGroup.LayoutParams.WRAP_CONTENT, Gravity.BOTTOM | Gravity.END);
		attributionParams.setMargins(dp(48), 0, 0, 0);
		root.addView(attribution, attributionParams);

		note = new TextView(context);
		note.setVisibility(View.GONE);
		note.setPadding(dp(10), dp(4), dp(10), dp(4));
		FrameLayout.LayoutParams noteParams = new FrameLayout.LayoutParams(ViewGroup.LayoutParams.WRAP_CONTENT, ViewGroup.LayoutParams.WRAP_CONTENT, Gravity.TOP | Gravity.START);
		noteParams.setMargins(dp(8), dp(8), dp(80), 0);
		root.addView(note, noteParams);

		// A low map (a phone on its side) has no room for four buttons on top of each other: they stand two by two.
		root.addOnLayoutChangeListener((view, l, t, r, b, oldL, oldT, oldR, oldB) -> {
			if (r - l != oldR - oldL || b - t != oldB - oldT) {
				view.post(this::fitHeight);
			}
		});
		// The map is mostly made after its place was laid out: no change of size follows then.
		root.post(this::fitHeight);
	}

	/** The controls for the map's present size: written only where it asks for another arrangement. */
	private void fitHeight() {
		int height = root.getHeight();

		if (height <= 0) {
			return;
		}

		boolean flat = height < dp(300);
		// Under the buttons (206 with their gaps) the panel needs another 241, and the map's own bottom row 100.
		boolean aside = height < dp(560);
		// The small part of a split screen: not even two rows fit, all four stand in one.
		boolean row = height < dp(118);
		int buttons = row ? 206 : flat ? 98 : 44;
		int right = 10 + buttons + 6;
		// Margins, padding and the rule between the switches and the link take 37.
		boolean tight = height < dp(37 + 40 * rows.size());
		boolean paired = tight && root.getWidth() >= dp(right + 10 + 2 * 190);

		if (flat != (zoomGroup.getOrientation() == LinearLayout.HORIZONTAL)) {
			turnButtons(flat);
		}

		if (row != (column.getOrientation() == LinearLayout.HORIZONTAL)) {
			LinearLayout.LayoutParams next = groupParams(row ? 0 : 10);

			next.leftMargin = row ? dp(10) : 0;
			lower.setLayoutParams(next);
			column.setOrientation(row ? LinearLayout.HORIZONTAL : LinearLayout.VERTICAL);
		}

		// Two rows of buttons end at 108, the "i" takes the last 44: lower still, it stands beside them.
		FrameLayout.LayoutParams corner = (FrameLayout.LayoutParams) attribution.getLayoutParams();
		int side = !row && height < dp(152) ? dp(10 + buttons) : 0;

		if (corner.rightMargin != side) {
			corner.rightMargin = side;
			attribution.setLayoutParams(corner);
		}

		if (aside != panelAside || right != panelRight || tight != panelTight || paired != panelPaired) {
			panelAside = aside;
			panelRight = right;
			panelTight = tight;
			panelPaired = paired;
			placePanel();
			rebuildRows();
			showAuto();
		}
	}

	private void turnButtons(boolean flat) {
		zoomDivider.setLayoutParams(new LinearLayout.LayoutParams(flat ? 1 : ViewGroup.LayoutParams.MATCH_PARENT, flat ? dp(44) : 1));
		zoomGroup.setOrientation(flat ? LinearLayout.HORIZONTAL : LinearLayout.VERTICAL);

		LinearLayout.LayoutParams second = groupParams(flat ? 0 : 10);
		second.leftMargin = flat ? dp(10) : 0;
		layerGroup.setLayoutParams(second);
		lower.setOrientation(flat ? LinearLayout.HORIZONTAL : LinearLayout.VERTICAL);
	}

	/** On a low map the layer panel stands beside the buttons instead of under them, with the map's whole height. */
	private void placePanel() {
		((ViewGroup) panelScroll.getParent()).removeView(panelScroll);

		if (panelAside) {
			FrameLayout.LayoutParams beside = new FrameLayout.LayoutParams(ViewGroup.LayoutParams.WRAP_CONTENT, ViewGroup.LayoutParams.WRAP_CONTENT, Gravity.TOP | Gravity.END);
			int gap = dp(panelTight ? 4 : 10);
			int pad = dp(panelTight ? 2 : 4);

			panel.setPadding(pad, pad, pad, pad);
			beside.setMargins(dp(10), gap, dp(panelRight), gap);
			root.addView(panelScroll, beside);
		} else {
			panel.setPadding(dp(4), dp(4), dp(4), dp(4));
			column.addView(panelScroll, panelParams());
		}
	}

	private LinearLayout.LayoutParams panelParams() {
		LinearLayout.LayoutParams p = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WRAP_CONTENT, ViewGroup.LayoutParams.WRAP_CONTENT);
		p.topMargin = dp(4);

		return p;
	}

	private int dp(float value) {
		return Math.round(value * context.getResources().getDisplayMetrics().density);
	}

	private LinearLayout.LayoutParams groupParams(int topDp) {
		LinearLayout.LayoutParams p = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WRAP_CONTENT, ViewGroup.LayoutParams.WRAP_CONTENT);
		p.topMargin = dp(topDp);

		return p;
	}

	private LinearLayout group() {
		LinearLayout g = new LinearLayout(context);

		g.setOrientation(LinearLayout.VERTICAL);
		g.setClipToOutline(true);

		return g;
	}

	private View iconButton(int glyph) {
		View v = new View(context);

		v.setTag(glyph);
		v.setClickable(true);
		v.setFocusable(true);
		v.setLayoutParams(new LinearLayout.LayoutParams(dp(44), dp(44)));

		return v;
	}

	// ---- state from the app ----

	void setLabels(String auto, String fit, String info, String in, String out) {
		autoLabel = auto;
		fitLabel = fit;
		infoLabel = info;
		zoomInLabel = in;
		zoomOutLabel = out;
		restyle();
	}

	void setAuto(boolean on) {
		autoOn = on;
		restyleAuto();
	}

	void setCredits(List<Credit> parts) {
		credits = parts;
		restyleCredits();
	}

	void setNote(String text) {
		if (text == null || text.isEmpty()) {
			note.setVisibility(View.GONE);

			return;
		}

		note.setText(text);
		note.setVisibility(View.VISIBLE);
	}

	void setRows(String title, List<Row> list, Map<String, Boolean> initial) {
		layerTitle = title == null ? "" : title;
		layerButton.setContentDescription(layerTitle);
		rows = list;
		state.clear();
		state.putAll(initial);
		layerGroup.setVisibility(rows.isEmpty() ? View.GONE : View.VISIBLE);

		if (rows.isEmpty()) {
			setPanelOpen(false);
		}

		rebuildRows();
		fitHeight();
	}

	Map<String, Boolean> state() {
		return state;
	}

	/** Anything the map moves closes the panel and the attribution (the page's movestart rule). */
	void closePopups() {
		setPanelOpen(false);
		setInfoOpen(false);
	}

	private void setInfoOpen(boolean open) {
		infoText.setVisibility(open ? View.VISIBLE : View.GONE);
		host.panelOpen(open || panelOpen);
	}

	/** Beside the buttons the panel reaches down to Auto-fit's place. */
	private void showAuto() {
		autoButton.setVisibility(panelOpen && panelAside ? View.GONE : View.VISIBLE);
	}

	private void setPanelOpen(boolean open) {
		if (open == panelOpen) {
			return;
		}

		panelOpen = open;
		layerButton.setActivated(open);
		showAuto();
		host.panelOpen(open || infoText.getVisibility() == View.VISIBLE);

		if (open) {
			panelScroll.setAlpha(0f);
			panelScroll.setVisibility(View.VISIBLE);
			panelScroll.animate().alpha(1f).setDuration(paint.motion ? 120 : 0).start();
		} else {
			panelScroll.animate().cancel();
			panelScroll.setVisibility(View.GONE);
		}
	}

	// ---- theme ----

	void setPaint(MapPaint value) {
		paint = value;
		restyle();
	}

	private GradientDrawable box(int fill, int stroke, float radiusDp) {
		GradientDrawable d = new GradientDrawable();

		d.setColor(fill);
		d.setStroke(Math.max(1, dp(1)), stroke);
		d.setCornerRadius(dp(radiusDp));

		return d;
	}

	private Drawable pressable(Drawable content, float radiusDp) {
		GradientDrawable mask = new GradientDrawable();

		mask.setColor(0xFFFFFFFF);
		mask.setCornerRadius(dp(radiusDp));

		return new RippleDrawable(ColorStateList.valueOf(MapPaint.alpha(paint.accent, 0.22)), content, mask);
	}

	private void restyle() {
		if (paint == null) {
			return;
		}

		for (LinearLayout g : new LinearLayout[] { zoomGroup, fitGroup, layerGroup }) {
			g.setBackground(box(paint.surface, paint.outline, 4));
			g.setPadding(dp(1), dp(1), dp(1), dp(1));
		}

		zoomDivider.setBackgroundColor(paint.outline);

		for (View v : new View[] { zoomIn, zoomOut, fitNow, layerButton }) {
			v.setBackground(pressable(new Glyph((Integer) v.getTag(), paint.ink, dp(18)), 3));
		}

		zoomIn.setContentDescription(zoomInLabel);
		zoomOut.setContentDescription(zoomOutLabel);
		fitNow.setContentDescription(fitLabel);
		layerButton.setContentDescription(layerTitle);

		panelScroll.setBackground(box(paint.surface, paint.outline, 4));

		infoButton.setTextColor(paint.inkMuted);
		infoButton.setBackground(new InsetCircle(MapPaint.alpha(paint.surface, 0.88), paint.outline, dp(11), Math.max(1, dp(1))));
		infoButton.setContentDescription(infoLabel);
		infoText.setBackground(box(paint.surface, paint.outline, 4));
		infoText.setTextColor(paint.inkMuted);
		infoText.setLinkTextColor(paint.ink);
		infoText.setTypeface(paint.regular());
		infoText.setTextSize(TypedValue.COMPLEX_UNIT_DIP, paint.rem(0.85f));

		note.setBackground(box(MapPaint.alpha(paint.surface, 0.88), paint.outline, 4));
		note.setTextColor(paint.inkMuted);
		note.setTypeface(paint.regular());
		note.setTextSize(TypedValue.COMPLEX_UNIT_DIP, paint.rem(0.85f));

		autoText.setTypeface(paint.bold());
		autoText.setTextSize(TypedValue.COMPLEX_UNIT_DIP, paint.rem(0.95f));
		autoText.setTextColor(paint.ink);

		restyleAuto();
		restyleCredits();
		rebuildRows();
	}

	private void restyleAuto() {
		if (paint == null) {
			return;
		}

		autoText.setText(autoLabel);
		autoButton.setContentDescription(autoLabel);
		autoButton.setSelected(autoOn);
		autoButton.setBackground(pressable(box(autoOn ? paint.accentSoft : paint.surface, autoOn ? paint.accent : paint.outline, 4), 4));

		GradientDrawable dot = new GradientDrawable();
		dot.setShape(GradientDrawable.OVAL);
		dot.setStroke(dp(2), autoOn ? paint.accent : paint.inkMuted);
		dot.setColor(autoOn ? paint.accent : 0);
		autoDot.setBackground(dot);
	}

	private void restyleCredits() {
		SpannableStringBuilder text = new SpannableStringBuilder();

		for (final Credit credit : credits) {
			int start = text.length();

			text.append(credit.text);

			if (credit.url != null && paint != null) {
				final int color = paint.ink;

				text.setSpan(
					new ClickableSpan() {
						@Override
						public void onClick(View widget) {
							host.open(credit.url);
						}

						@Override
						public void updateDrawState(TextPaint ds) {
							ds.setColor(color);
							ds.setUnderlineText(true);
						}
					},
					start,
					text.length(),
					Spanned.SPAN_EXCLUSIVE_EXCLUSIVE);
			}
		}

		infoText.setText(text);
	}

	private void rebuildRows() {
		panel.removeAllViews();

		if (paint == null) {
			return;
		}

		boolean sawLink = false;
		LinearLayout pair = null;

		for (final Row row : rows) {
			if (row.link && !sawLink && !panelTight && panel.getChildCount() > 0) {
				// Not a plain View: that one takes all the width it is offered, and the panel with it.
				View rule = new FrameLayout(context);
				LinearLayout.LayoutParams ruleParams = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, Math.max(1, dp(1)));
				ruleParams.setMargins(dp(8), dp(4), dp(8), dp(4));
				rule.setBackgroundColor(paint.outline);
				panel.addView(rule, ruleParams);
			}

			sawLink = sawLink || row.link;

			LinearLayout line = new LinearLayout(context);
			line.setOrientation(LinearLayout.HORIZONTAL);
			line.setGravity(Gravity.CENTER_VERTICAL);
			line.setMinimumHeight(dp(panelAside ? 40 : 44));
			line.setMinimumWidth(dp(panelPaired ? 190 : 232));
			line.setPadding(dp(12), dp(6), dp(12), dp(6));
			line.setClickable(true);
			line.setFocusable(true);
			line.setBackground(pressable(new ColorDrawable(0), 4));

			final View check = new View(context);

			if (!row.link) {
				LinearLayout.LayoutParams checkParams = new LinearLayout.LayoutParams(dp(20), dp(20));
				checkParams.rightMargin = dp(12);
				line.addView(check, checkParams);
			}

			TextView label = new TextView(context);
			label.setText(row.label);
			label.setTextColor(paint.ink);
			label.setTypeface(paint.bold());
			label.setTextSize(TypedValue.COMPLEX_UNIT_DIP, paint.rem(0.95f));
			line.addView(label, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1));

			if (row.link) {
				TextView more = new TextView(context);
				more.setText("›");
				more.setTextColor(paint.inkMuted);
				more.setTextSize(TypedValue.COMPLEX_UNIT_DIP, paint.rem(1.3f));
				line.addView(more);
				line.setContentDescription(row.label);
				line.setOnClickListener(v -> {
					setPanelOpen(false);
					host.layersChanged(row.id);
				});
			} else {
				paintCheck(check, Boolean.TRUE.equals(state.get(row.id)));
				line.setContentDescription(row.label);
				line.setAccessibilityDelegate(new View.AccessibilityDelegate() {
					@Override
					@SuppressWarnings("deprecation")
					public void onInitializeAccessibilityNodeInfo(View view, AccessibilityNodeInfo info) {
						super.onInitializeAccessibilityNodeInfo(view, info);
						info.setClassName("android.widget.CheckBox");
						info.setCheckable(true);
						info.setChecked(Boolean.TRUE.equals(state.get(row.id)));
					}
				});
				line.setOnClickListener(v -> {
					boolean on = !Boolean.TRUE.equals(state.get(row.id));

					state.put(row.id, on);
					paintCheck(check, on);
					host.layersChanged(null);
				});
			}

			if (!panelPaired || row.link) {
				panel.addView(line);
				pair = null;
			} else {
				boolean second = pair != null;

				if (!second) {
					pair = new LinearLayout(context);
					panel.addView(pair);
				}

				pair.addView(line, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.MATCH_PARENT, 1));

				if (second) {
					pair = null;
				}
			}
		}
	}

	private void paintCheck(View check, boolean on) {
		check.setBackground(new CheckBox(on, paint.accent, paint.inkMuted, MapPaint.readableInk(paint.accent), dp(2), dp(5)));
		check.setSelected(on);
	}

	// ---- drawables ----

	/** The control glyphs of the page, on a 24-unit grid, stroked like the app's icons. */
	static final class Glyph extends Drawable {
		static final int PLUS = 1;
		static final int MINUS = 2;
		static final int FIT = 3;
		static final int LAYERS = 4;

		private final int kind;
		private final int size;
		private final Paint stroke = new Paint(Paint.ANTI_ALIAS_FLAG);
		private final Paint solid = new Paint(Paint.ANTI_ALIAS_FLAG);

		Glyph(int kind, int color, int size) {
			this.kind = kind;
			this.size = size;
			stroke.setStyle(Paint.Style.STROKE);
			stroke.setStrokeCap(Paint.Cap.ROUND);
			stroke.setStrokeJoin(Paint.Join.ROUND);
			stroke.setColor(color);
			solid.setStyle(Paint.Style.FILL);
			solid.setColor(color);
		}

		@Override
		public void draw(Canvas canvas) {
			float k = size / 24f;
			float left = getBounds().exactCenterX() - size / 2f;
			float top = getBounds().exactCenterY() - size / 2f;
			Path path = new Path();

			stroke.setStrokeWidth(2 * k);

			switch (kind) {
				case PLUS:
					path.moveTo(5, 12);
					path.lineTo(19, 12);
					path.moveTo(12, 5);
					path.lineTo(12, 19);
					break;
				case MINUS:
					path.moveTo(5, 12);
					path.lineTo(19, 12);
					break;
				case FIT:
					path.moveTo(4, 9);
					path.lineTo(4, 4);
					path.lineTo(9, 4);
					path.moveTo(20, 9);
					path.lineTo(20, 4);
					path.lineTo(15, 4);
					path.moveTo(4, 15);
					path.lineTo(4, 20);
					path.lineTo(9, 20);
					path.moveTo(20, 15);
					path.lineTo(20, 20);
					path.lineTo(15, 20);
					break;
				default:
					Path top3 = new Path();
					top3.moveTo(12, 3);
					top3.lineTo(21, 8);
					top3.lineTo(12, 13);
					top3.lineTo(3, 8);
					top3.close();
					android.graphics.Matrix m = new android.graphics.Matrix();
					m.setScale(k, k);
					m.postTranslate(left, top);
					top3.transform(m);
					canvas.drawPath(top3, solid);
					path.moveTo(3, 13);
					path.lineTo(12, 18);
					path.lineTo(21, 13);
					break;
			}

			android.graphics.Matrix matrix = new android.graphics.Matrix();
			matrix.setScale(k, k);
			matrix.postTranslate(left, top);
			path.transform(matrix);
			canvas.drawPath(path, stroke);
		}

		@Override
		public void setAlpha(int alpha) {
			stroke.setAlpha(alpha);
			solid.setAlpha(alpha);
		}

		@Override
		public void setColorFilter(ColorFilter colorFilter) {
			stroke.setColorFilter(colorFilter);
			solid.setColorFilter(colorFilter);
		}

		@Override
		public int getOpacity() {
			return PixelFormat.TRANSLUCENT;
		}
	}

	/** The attribution dot: a translucent circle with an outline, drawn inside the view's padding. */
	static final class InsetCircle extends Drawable {
		private final Paint fill = new Paint(Paint.ANTI_ALIAS_FLAG);
		private final Paint line = new Paint(Paint.ANTI_ALIAS_FLAG);
		private final float radius;

		InsetCircle(int fillColor, int lineColor, float radius, float width) {
			this.radius = radius;
			fill.setColor(fillColor);
			line.setColor(lineColor);
			line.setStyle(Paint.Style.STROKE);
			line.setStrokeWidth(width);
		}

		@Override
		public void draw(Canvas canvas) {
			float cx = getBounds().exactCenterX();
			float cy = getBounds().exactCenterY();

			canvas.drawCircle(cx, cy, radius, fill);
			canvas.drawCircle(cx, cy, radius - line.getStrokeWidth() / 2, line);
		}

		@Override
		public void setAlpha(int alpha) {
			fill.setAlpha(alpha);
		}

		@Override
		public void setColorFilter(ColorFilter colorFilter) {
			fill.setColorFilter(colorFilter);
		}

		@Override
		public int getOpacity() {
			return PixelFormat.TRANSLUCENT;
		}
	}

	/** The panel's checkbox: an outlined square, filled with the accent and a tick when on. */
	static final class CheckBox extends Drawable {
		private final boolean on;
		private final Paint box = new Paint(Paint.ANTI_ALIAS_FLAG);
		private final Paint tick = new Paint(Paint.ANTI_ALIAS_FLAG);
		private final float width;
		private final float radius;

		CheckBox(boolean on, int accent, int muted, int onAccent, float width, float radius) {
			this.on = on;
			this.width = width;
			this.radius = radius;
			box.setColor(on ? accent : muted);
			box.setStyle(on ? Paint.Style.FILL : Paint.Style.STROKE);
			box.setStrokeWidth(width);
			tick.setColor(onAccent);
			tick.setStyle(Paint.Style.STROKE);
			tick.setStrokeWidth(width);
			tick.setStrokeCap(Paint.Cap.SQUARE);
		}

		@Override
		public void draw(Canvas canvas) {
			android.graphics.RectF r = new android.graphics.RectF(getBounds());

			r.inset(width / 2, width / 2);
			canvas.drawRoundRect(r, radius, radius, box);

			if (on) {
				float w = getBounds().width();
				float h = getBounds().height();
				Path p = new Path();

				p.moveTo(getBounds().left + w * 0.27f, getBounds().top + h * 0.52f);
				p.lineTo(getBounds().left + w * 0.43f, getBounds().top + h * 0.68f);
				p.lineTo(getBounds().left + w * 0.74f, getBounds().top + h * 0.34f);
				canvas.drawPath(p, tick);
			}
		}

		@Override
		public void setAlpha(int alpha) {
			box.setAlpha(alpha);
		}

		@Override
		public void setColorFilter(ColorFilter colorFilter) {
			box.setColorFilter(colorFilter);
		}

		@Override
		public int getOpacity() {
			return PixelFormat.TRANSLUCENT;
		}
	}
}
