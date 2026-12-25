using Android.Content.Res;
using Google.Android.Material.TextField;
using Microsoft.Maui.Handlers;
using Microsoft.Maui.Platform;

namespace DDjourneys.Platforms.Android;

/// <summary>
/// Removes the native Android decorations that would otherwise show up in the framework's default
/// colour: the underline of entries and pickers. The text fields keep the app's own ink colours.
/// </summary>
internal static class NativeStyling
{
	public static void Install()
	{
		EntryHandler.Mapper.AppendToMapping("DDjourneysNoUnderline",
			(handler, _) => ClearFrame(handler.PlatformView));

		EditorHandler.Mapper.AppendToMapping("DDjourneysNoUnderline",
			(handler, _) => ClearFrame(handler.PlatformView));

		DatePickerHandler.Mapper.AppendToMapping("DDjourneysNoUnderline",
			(handler, _) => ClearFrame(handler.PlatformView));

		TimePickerHandler.Mapper.AppendToMapping("DDjourneysNoUnderline",
			(handler, _) => ClearFrame(handler.PlatformView));

		PickerHandler.Mapper.AppendToMapping("DDjourneysNoUnderline",
			(handler, _) => ClearFrame(handler.PlatformView));

		// With UseMaterial3 MAUI builds these controls through its second handler family (EntryHandler2 ...,
		// Material3Controls): the mappings above never run for them, so the same clean-up is attached there too.
		EntryHandler2.Mapper.AppendToMapping("DDjourneysNoUnderline",
			(handler, _) => ClearFrame(handler.PlatformView));

		EditorHandler2.Mapper.AppendToMapping("DDjourneysNoUnderline",
			(handler, _) => ClearFrame(handler.PlatformView));

		// Material 3 shows a placeholder as the layout's FLOATING label (MAUI: EntryHandler2.MapPlaceholder sets
		// TextInputLayout.Hint): on focus it shrinks and moves above the text, into room the frameless field does
		// not have - the place search's "Station, stop or address" stood cut off at the card's top edge, and the
		// field was taller than its row. The placeholder is the edit text's own hint here: it stays where the text
		// will be and goes when something is typed. Keyed by the property, so it runs after MAUI's own mapping.
		EntryHandler2.Mapper.AppendToMapping(nameof(IEntry.Placeholder),
			(handler, entry) => InlineHint(handler.PlatformView, entry.Placeholder));

		EntryHandler2.Mapper.AppendToMapping(nameof(IEntry.PlaceholderColor),
			(handler, entry) => InlineHint(handler.PlatformView, entry.Placeholder));

		PickerHandler2.Mapper.AppendToMapping("DDjourneysNoUnderline",
			(handler, _) => ClearFrame(handler.PlatformView));

		// A horizontal ScrollView is a NestedScrollView (MAUI's MauiScrollView) around a HorizontalScrollView. The
		// outer view starts a VERTICAL nested scroll on touch-down and stops it only when its intercept sees the
		// up - which never happens once the inner view claims a sideways drag. The page's ScrollView then
		// believes a child is still scrolling vertically and stops intercepting drags (any page scroll that
		// starts on a tappable element did nothing until the strip was touched again). A sideways strip has no
		// vertical scroll to share, so it takes no part in nested scrolling at all. Its ends fade out where it goes on:
		// a long stop name or a row of chips no longer looks cut off.
		ScrollViewHandler.Mapper.AppendToMapping(nameof(IScrollView.Orientation), (handler, view) =>
		{
			bool sideways = view.Orientation == ScrollOrientation.Horizontal;
			handler.PlatformView.NestedScrollingEnabled = !sideways;

			if (sideways && handler.PlatformView.GetChildAt(0) is global::Android.Widget.HorizontalScrollView strip)
			{
				strip.HorizontalFadingEdgeEnabled = true;
				strip.SetFadingEdgeLength((int)strip.Context!.ToPixels(20));
			}
		});

		DatePickerHandler2.Mapper.AppendToMapping(
			"DDjourneysNoUnderline",
			(handler, _) =>
			{
				ClearFrame(handler.PlatformView);
				Compact(handler.PlatformView);
			});

		TimePickerHandler2.Mapper.AppendToMapping(
			"DDjourneysNoUnderline",
			(handler, _) =>
			{
				ClearFrame(handler.PlatformView);
				Compact(handler.PlatformView);
			});
	}

	/// <summary>
	/// A Material 3 date or time field (MAUI's <see cref="MauiMaterialDateTimePickerBase"/>) as one slim row in the
	/// app's terms: no room kept for a floating label it never shows, the edit text's 16 dp of outlined-box padding
	/// cut to a row's, the trailing calendar/clock icon in the accent like every other icon (Material tints it
	/// black), and the WHOLE field opens the dialog - MAUI wires only the trailing icon, a tap on the date did nothing.
	/// </summary>
	private static void Compact(MauiMaterialDateTimePickerBase picker)
	{
		picker.HintEnabled = false;
		picker.SetMinimumHeight(0);
		TintIcon(picker);

		if (picker.InputEditText is not { } edit) return;

		float density = picker.Resources?.DisplayMetrics?.Density ?? 1f;
		int vertical = (int)Math.Round(6 * density);
		int start = (int)Math.Round(4 * density);

		if (edit.PaddingTop != vertical || edit.PaddingBottom != vertical || edit.PaddingStart != start)
		{
			edit.SetPaddingRelative(start, vertical, edit.PaddingEnd, vertical);
		}

		edit.SetMinHeight(0);
		edit.SetMinimumHeight(0);
		edit.Clickable = true;
		edit.Click -= OpenPicker;
		edit.Click += OpenPicker;
	}

	private static void TintIcon(MauiMaterialDateTimePickerBase picker)
	{
		int argb = AccentArgb();

		if (Icons.TryGetValue(picker, out object? last) && last is int known && known == argb) return;

		Icons.AddOrUpdate(picker, argb);
		picker.SetEndIconTintList(ColorStateList.ValueOf(new global::Android.Graphics.Color(argb)));
	}

	private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<global::Android.Views.View, object> Icons = [];

	private static void InlineHint(global::Android.Views.View view, string? placeholder)
	{
		if (view is not TextInputLayout { EditText: { } edit } layout) return;

		// Switching the floating label off hands a hint the layout holds back to the edit text; with it off the
		// layout ignores every later Hint (TextInputLayout.setHint), so the text is set here.
		if (layout.HintEnabled) layout.HintEnabled = false;

		if (edit.Hint != placeholder) edit.Hint = placeholder;

		if (layout.DefaultHintTextColor is { } colors) edit.SetHintTextColor(colors);

		// One row high, not Material's 56 dp box: 48 dp is also the height of the clear button, so the field does not grow
		// when that appears with the first letter. Larger text still makes it taller.
		float density = layout.Resources?.DisplayMetrics?.Density ?? 1f;
		int vertical = (int)Math.Round(6 * density);

		if (edit.PaddingTop != vertical || edit.PaddingBottom != vertical)
		{
			edit.SetPaddingRelative(edit.PaddingStart, vertical, edit.PaddingEnd, vertical);
		}

		layout.SetMinimumHeight(0);
		edit.SetMinHeight((int)Math.Round(48 * density));
	}

	private static void OpenPicker(object? sender, EventArgs e)
	{
		for (global::Android.Views.IViewParent? parent = (sender as global::Android.Views.View)?.Parent; parent is not null; parent = parent.Parent)
		{
			if (parent is MauiMaterialDateTimePickerBase picker)
			{
				picker.ShowPicker?.Invoke();

				return;
			}
		}
	}

	private static int AccentArgb()
	{
		Color accent = Support.Theme.ColorOf("Accent", Colors.Gray);

		return global::Android.Graphics.Color.Argb(255, (int)Math.Round(accent.Red * 255), (int)Math.Round(accent.Green * 255), (int)Math.Round(accent.Blue * 255));
	}

	/// <summary>
	/// Every layout pass of the activity's window looks for text layouts that have a frame again and clears them. The
	/// handler mappers above can be bypassed (Material 3 builds its fields in its own way and applies its outline after
	/// them), a pass over the window cannot: nothing the app shows keeps a native frame, whoever created it.
	/// </summary>
	public static void Watch(global::Android.App.Activity activity)
	{
		global::Android.Views.View? decor = activity.Window?.DecorView;

		if (decor?.ViewTreeObserver is not { IsAlive: true } observer) return;

		_sweeper ??= new FrameSweeper();
		observer.RemoveOnGlobalLayoutListener(_sweeper);
		observer.AddOnGlobalLayoutListener(_sweeper);
		_sweeper.Root = decor;

		if (!_themeHooked)
		{
			_themeHooked = true;

			// A theme change need not cause a layout pass: carets and handles are repainted at once.
			FrameSweeper sweeper = _sweeper;

			Support.Theme.Changed += (_, _) => sweeper.Root?.Post(() => FrameSweeper.Sweep(sweeper.Root));
		}

		FrameSweeper.Sweep(decor);
	}

	private static bool _themeHooked;

	// The native views of the app's inputs (Entry, Editor, the pickers), registered by the handler mappers.
	private static readonly List<WeakReference<global::Android.Views.View>> Inputs = [];

	private static void SweepInputs()
	{
		for (int i = Inputs.Count - 1; i >= 0; i--)
		{
			if (!Inputs[i].TryGetTarget(out global::Android.Views.View? view) || view.Handle == IntPtr.Zero)
			{
				Inputs.RemoveAt(i);

				continue;
			}

			// Off the window (a page under another one): nothing to see, nothing to do.
			if (!view.IsAttachedToWindow) continue;

			StripBox(view);

			// Its page may have been behind another one when the theme changed: the window sweep did not meet it.
			if (view is MauiMaterialDateTimePickerBase picker) TintIcon(picker);

			if ((view as global::Android.Widget.EditText ?? (view as TextInputLayout)?.EditText) is { } edit)
			{
				Tint(edit);
			}
		}
	}

	private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<global::Android.Widget.EditText, object> Carets = [];

	/// <summary>
	/// The caret, the drop under it and the two selection handles wear the palette's accent instead of the system's, and
	/// follow it when the theme changes. Their drawables are copies (the system's are shared) tinted with the accent; the
	/// selection highlight is the accent at a third of its strength. Android 10 and later (the setters do not exist before).
	/// </summary>
	private static void Tint(global::Android.Widget.EditText edit)
	{
		if (!OperatingSystem.IsAndroidVersionAtLeast(29)) return;

		int argb = AccentArgb();

		if (Carets.TryGetValue(edit, out object? last) && last is int known && known == argb) return;

		Carets.Remove(edit);
		Carets.Add(edit, argb);

		edit.TextCursorDrawable = Tinted(edit.TextCursorDrawable, argb);
		edit.TextSelectHandle = Tinted(edit.TextSelectHandle, argb);
		edit.TextSelectHandleLeft = Tinted(edit.TextSelectHandleLeft, argb);
		edit.TextSelectHandleRight = Tinted(edit.TextSelectHandleRight, argb);
		edit.SetHighlightColor(global::Android.Graphics.Color.Argb(0x55, (argb >> 16) & 0xFF, (argb >> 8) & 0xFF, argb & 0xFF));
	}

	private static global::Android.Graphics.Drawables.Drawable? Tinted(global::Android.Graphics.Drawables.Drawable? source, int argb)
	{
		if (source is null) return null;

		global::Android.Graphics.Drawables.Drawable copy = source.GetConstantState()?.NewDrawable()?.Mutate() ?? source.Mutate();

		copy.SetTint(argb);

		return copy;
	}

	private static FrameSweeper? _sweeper;

	private sealed class FrameSweeper : Java.Lang.Object, global::Android.Views.ViewTreeObserver.IOnGlobalLayoutListener
	{
		public global::Android.Views.View? Root { get; set; }

		// A layout pass happens all the time (every scroll that changes a size, every list update, every text
		// that changes its width): only the few input views the handlers registered are looked at then. Walking
		// the whole window here meant one JNI call and one managed wrapper per native view, per layout pass -
		// thousands on a full page, and the garbage of it; the whole-window sweep is kept for the moments that
		// can bring in something new (resume, theme change).
		public void OnGlobalLayout() => SweepInputs();

		public static void Sweep(global::Android.Views.View? view)
		{
			if (view is null) return;

			if (view is global::Android.Widget.EditText edit)
			{
				Tint(edit);
			}

			if (view is TextInputLayout layout)
			{
				Strip(layout);
			}

			// The trailing icon follows the accent of the new palette.
			if (view is MauiMaterialDateTimePickerBase picker)
			{
				TintIcon(picker);
			}

			if (view is global::Android.Views.ViewGroup group)
			{
				for (int i = 0; i < group.ChildCount; i++)
				{
					if (group.GetChildAt(i) is { } child)
					{
						Sweep(child);
					}
				}
			}
		}
	}

	/// <summary>
	/// An entry has no frame of its own here: the card around it draws the only contour. Besides the underline this clears
	/// the outlined box that Material 3 puts around an entry (a <see cref="TextInputLayout"/>). With Material 3 the native
	/// view can be the layout itself, sit inside it, or hold it, and the layout may attach after the mapping ran, so every
	/// case is covered, again when the view attaches to the window and once more after the first layout.
	/// </summary>
	private static void ClearFrame(global::Android.Views.View? view)
	{
		if (view is null) return;

		ClearUnderline(view);
		view.Background = null;
		StripBox(view);

		view.Post(() => StripBox(view));

		if (!Hooked.TryGetValue(view, out _))
		{
			Hooked.Add(view, new object());
			Inputs.Add(new WeakReference<global::Android.Views.View>(view));
			view.ViewAttachedToWindow += (_, _) => StripBox(view);
			view.LayoutChange += (_, _) => StripBox(view);
		}
	}

	private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<global::Android.Views.View, object> Hooked = [];

	private static void StripBox(global::Android.Views.View view)
	{
		if (view is TextInputLayout self)
		{
			Strip(self);
		}

		for (global::Android.Views.IViewParent? parent = view.Parent; parent is not null; parent = parent.Parent)
		{
			if (parent is TextInputLayout layout)
			{
				Strip(layout);
			}

			if (parent is not global::Android.Views.View) break;
		}

		if (view is global::Android.Views.ViewGroup group)
		{
			for (int i = 0; i < group.ChildCount; i++)
			{
				if (group.GetChildAt(i) is TextInputLayout inner)
				{
					Strip(inner);
				}
			}
		}
	}

	private static void Strip(TextInputLayout layout)
	{
		// The text layout draws the box by giving its EditText the box drawable as background (TextInputLayout
		// assigns it when the box mode is set, and switching the mode to none does not take it away again), so the
		// frame survives unless the EditText itself is cleared as well.
		global::Android.Widget.EditText? edit = layout.EditText;

		// Only when something is left to remove: LayoutChange fires often, and changing a view there asks for a new layout.
		if (layout.BoxBackgroundMode == TextInputLayout.BoxBackgroundNone
			&& layout.BoxStrokeWidth == 0
			&& layout.BoxStrokeWidthFocused == 0
			&& layout.Background is null
			&& edit?.Background is null)
		{
			return;
		}

		global::DDjourneys.Core.Diagnostics.DiagnosticLog.Write($"[UI] entry frame removed (box mode {layout.BoxBackgroundMode}, edit text background {edit?.Background?.GetType().Name ?? "none"})");

		layout.BoxBackgroundMode = TextInputLayout.BoxBackgroundNone;
		layout.BoxStrokeWidth = 0;
		layout.BoxStrokeWidthFocused = 0;
		layout.SetBoxStrokeColorStateList(ColorStateList.ValueOf(global::Android.Graphics.Color.Transparent));
		layout.Background = null;

		edit?.Background = null;
	}

	private static void ClearUnderline(global::Android.Views.View? view)
	{
		if (view is null) return;

		view.BackgroundTintList = ColorStateList.ValueOf(global::Android.Graphics.Color.Transparent);
	}
}
