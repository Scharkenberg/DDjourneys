using System.Runtime.CompilerServices;
using Android.Content.Res;
using Android.Views.InputMethods;
using Android.Widget;
using DDjourneys.Core.Diagnostics;
using Google.Android.Material.TextField;
using Microsoft.Maui.Handlers;
using Microsoft.Maui.Platform;
using AColor = Android.Graphics.Color;
using AView = Android.Views.View;
using Drawable = Android.Graphics.Drawables.Drawable;

namespace DDjourneys.Platforms.Android;

/// <summary>
/// The app's cards draw the only contour: the outlined box Material 3 puts around entries and date fields goes, their caret,
/// handles and icons wear the palette's accent. With UseMaterial3 MAUI builds them through its second handler family
/// (EntryHandler2 ...), whose native views are <see cref="TextInputLayout"/>s.
/// </summary>
internal static class NativeStyling
{
	private const string Key = "DDjourneysNoFrame";

	/// <summary>The native views of the inputs, for a new accent.</summary>
	private static readonly List<WeakReference<TextInputLayout>> Inputs = [];

	/// <summary>The accent an input wears; one that is in here has its events hooked.</summary>
	private static readonly ConditionalWeakTable<TextInputLayout, StrongBox<int>> Accents = [];

	/// <summary>The page frame's safe area without the keyboard; a value of its own, told from a layout's default.</summary>
	internal static readonly SafeAreaEdges OffTheBars = new(SafeAreaRegions.Container);

	public static void Install()
	{
		Support.Theme.Changed += (_, _) => MainThread.BeginInvokeOnMainThread(Refresh);

		EntryHandler2.Mapper.AppendToMapping(Key, (handler, entry) =>
		{
			// Before Dress, which knows from then on that this input is hooked.
			if (!Accents.TryGetValue(handler.PlatformView, out _) && handler.PlatformView.EditText is { } edit) TakeAction(edit, new(entry));

			Dress(handler.PlatformView);

			if (entry is not VisualElement field) return;

			field.Focused -= OnFocused;
			field.Focused += OnFocused;
		});

		// A page frame changes its edges only for the keyboard that is about to come, whose insets are asked for then: MAUI's
		// mapping would take the padding away first and lay the page out twice.
		LayoutHandler.Mapper.ModifyMapping(nameof(Layout.SafeAreaEdges), (handler, view, map) =>
		{
			if (view is not Element { Parent: Support.FramedPage }) map?.Invoke(handler, view);
		});

		// Material 3 shows a placeholder as the layout's floating label, which moves above the text on focus, where the
		// frameless field has no room: here it is the edit text's own hint. Keyed by the property, so it runs after MAUI's
		// own mapping.
		EntryHandler2.Mapper.AppendToMapping(nameof(IEntry.Placeholder), (handler, entry) => InlineHint(handler.PlatformView, entry.Placeholder));
		EntryHandler2.Mapper.AppendToMapping(nameof(IEntry.PlaceholderColor), (handler, entry) => InlineHint(handler.PlatformView, entry.Placeholder));

		// Rows stand where they belong at once: Android's own animator faded results in one after the other and let the footer
		// slide down from the middle of the page.
		Microsoft.Maui.Controls.Handlers.Items.CollectionViewHandler.Mapper.AppendToMapping(Key,
			(handler, _) => handler.PlatformView.SetItemAnimator(null));

		// Android cuts the content of a border at the content's own edge, padding or not: the press circle of an icon button that
		// ends there (Nudge.IconAtEdge) lost its side. The border's shape still clips.
		BorderHandler.Mapper.AppendToMapping(Key, (handler, _) => handler.PlatformView.SetClipChildren(false));

		DatePickerHandler2.Mapper.AppendToMapping(Key, (handler, _) => Compact(handler.PlatformView));
		TimePickerHandler2.Mapper.AppendToMapping(Key, (handler, _) => Compact(handler.PlatformView));

		// A horizontal ScrollView is a NestedScrollView (MauiScrollView) around a HorizontalScrollView. The outer one starts a
		// vertical nested scroll on touch-down and never stops it once the inner one claims a sideways drag; the page's
		// ScrollView then ignores drags that start on a tappable element. A sideways strip shares no vertical scroll, so it
		// takes no part. Its ends fade out where it goes on: a cut stop name or chip looked like a mistake.
		ScrollViewHandler.Mapper.AppendToMapping(nameof(IScrollView.Orientation), (handler, view) =>
		{
			bool sideways = view.Orientation == ScrollOrientation.Horizontal;
			handler.PlatformView.NestedScrollingEnabled = !sideways;

			if (sideways && handler.PlatformView.GetChildAt(0) is HorizontalScrollView strip)
			{
				strip.HorizontalFadingEdgeEnabled = true;
				strip.SetFadingEdgeLength((int)strip.Context!.ToPixels(20));
			}
		});
	}

	/// <summary>Every input on the window again: a new accent, or a frame Material has put back while the app was away.</summary>
	public static void Refresh()
	{
		for (int i = Inputs.Count - 1; i >= 0; i--)
		{
			if (!Inputs[i].TryGetTarget(out TextInputLayout? input) || input.Handle == IntPtr.Zero) Inputs.RemoveAt(i);
			else if (input.IsAttachedToWindow) Paint(input);
		}
	}

	private static void OnFocused(object? sender, FocusEventArgs e) => Support.FramedPage.AvoidKeyboard(e.VisualElement);

	/// <summary>
	/// The keyboard's search, go and send keys. MAUI compares them with the field's whole options and misses them once a flag is
	/// among those (below): Android then made an Enter of the key, which also closes the keyboard. Runs after MAUI's own.
	/// </summary>
	private static void TakeAction(EditText edit, WeakReference<IEntry> entry) => edit.EditorAction += (_, e) =>
	{
		if (e.Handled || e.Event is not null || e.ActionId is not (ImeAction.Search or ImeAction.Go or ImeAction.Send)) return;

		e.Handled = true;
		if (entry.TryGetTarget(out IEntry? field)) field.Completed();
	};

	private static void Dress(TextInputLayout input)
	{
		input.BackgroundTintList = ColorStateList.ValueOf(AColor.Transparent);
		Paint(input);

		// Material finishes the box after the mapping has run.
		input.Post(() => Strip(input));

		if (Accents.TryGetValue(input, out _)) return;

		Accents.Add(input, new StrongBox<int>());
		Inputs.Add(new WeakReference<TextInputLayout>(input));

		// A page behind another one when the accent changed gets it when it comes back.
		input.ViewAttachedToWindow += static (sender, _) =>
		{
			Paint((TextInputLayout)sender!);

			// With the phone on its side Android put a full-screen field of its own over the page and its suggestions. MAUI writes
			// the options whole each time the field enters the window, just before this.
			if (((TextInputLayout)sender!).EditText is { } edit) edit.ImeOptions |= (ImeAction)(ImeFlags.NoFullscreen | ImeFlags.NoExtractUi);
		};
		input.LayoutChange += static (sender, _) => Strip((TextInputLayout)sender!);
	}

	private static void Paint(TextInputLayout input)
	{
		Strip(input);

		int accent = AccentArgb();

		if (!Accents.TryGetValue(input, out StrongBox<int>? worn) || worn.Value == accent) return;

		worn.Value = accent;

		// The trailing calendar or clock.
		if (input is MauiMaterialDateTimePickerBase) input.SetEndIconTintList(ColorStateList.ValueOf(new AColor(accent)));
		if (input.EditText is { } edit) Tint(edit, accent);
	}

	private static void Strip(TextInputLayout layout)
	{
		// The layout draws its box as the background of its edit text, and switching the box mode off does not take it away.
		EditText? edit = layout.EditText;

		// Only when something is left to remove: LayoutChange fires often, and changing a view there asks for a new layout.
		if (layout.BoxBackgroundMode == TextInputLayout.BoxBackgroundNone && layout.BoxStrokeWidth == 0
			&& layout.BoxStrokeWidthFocused == 0 && layout.Background is null && edit?.Background is null)
		{
			return;
		}

		DiagnosticLog.Write($"[UI] entry frame removed (box mode {layout.BoxBackgroundMode}, edit text background {edit?.Background?.GetType().Name ?? "none"})");

		layout.BoxBackgroundMode = TextInputLayout.BoxBackgroundNone;
		layout.BoxStrokeWidth = 0;
		layout.BoxStrokeWidthFocused = 0;
		layout.SetBoxStrokeColorStateList(ColorStateList.ValueOf(AColor.Transparent));
		layout.Background = null;

		edit?.Background = null;
	}

	/// <summary>
	/// The caret, the drop under it and the two selection handles in the accent: copies of the system's drawables, which are
	/// shared. Android 10 and later (the setters do not exist before).
	/// </summary>
	private static void Tint(EditText edit, int accent)
	{
		if (!OperatingSystem.IsAndroidVersionAtLeast(29)) return;

		edit.TextCursorDrawable = Tinted(edit.TextCursorDrawable, accent);
		edit.TextSelectHandle = Tinted(edit.TextSelectHandle, accent);
		edit.TextSelectHandleLeft = Tinted(edit.TextSelectHandleLeft, accent);
		edit.TextSelectHandleRight = Tinted(edit.TextSelectHandleRight, accent);
		edit.SetHighlightColor(AColor.Argb(0x55, (accent >> 16) & 0xFF, (accent >> 8) & 0xFF, accent & 0xFF));
	}

	private static Drawable? Tinted(Drawable? source, int accent)
	{
		if (source is null) return null;

		Drawable copy = source.GetConstantState()?.NewDrawable()?.Mutate() ?? source.Mutate();

		copy.SetTint(accent);

		return copy;
	}

	private static int AccentArgb() => Support.Theme.ColorOf("Accent", Colors.Gray).ToPlatform().ToArgb();

	/// <summary>
	/// A date or time field as one slim row: no room for a floating label it never shows, not the outlined box's 16 dp of
	/// padding, and the whole field opens the dialog (MAUI wires only the trailing icon).
	/// </summary>
	private static void Compact(MauiMaterialDateTimePickerBase picker)
	{
		Dress(picker);

		picker.HintEnabled = false;
		picker.SetMinimumHeight(0);

		if (picker.InputEditText is not { } edit) return;

		int vertical = (int)Math.Round(picker.Context!.ToPixels(6));
		int start = (int)Math.Round(picker.Context!.ToPixels(4));

		edit.SetPaddingRelative(start, vertical, edit.PaddingEnd, vertical);
		edit.SetMinHeight(0);
		edit.SetMinimumHeight(0);
		edit.Clickable = true;
		edit.Click -= OpenPicker;
		edit.Click += OpenPicker;
	}

	private static void OpenPicker(object? sender, EventArgs e)
	{
		for (global::Android.Views.IViewParent? parent = ((AView)sender!).Parent; parent is not null; parent = parent.Parent)
		{
			if (parent is not MauiMaterialDateTimePickerBase picker) continue;

			picker.ShowPicker?.Invoke();

			return;
		}
	}

	private static void InlineHint(TextInputLayout layout, string? placeholder)
	{
		if (layout.EditText is not { } edit) return;

		// Switching the floating label off hands a hint the layout holds back to the edit text; with it off the
		// layout ignores every later Hint (TextInputLayout.setHint), so the text is set here.
		if (layout.HintEnabled) layout.HintEnabled = false;

		if (edit.Hint != placeholder) edit.Hint = placeholder;

		if (layout.DefaultHintTextColor is { } colors) edit.SetHintTextColor(colors);

		// One row high, not Material's 56 dp box: 48 dp is also the height of the clear button, so the field does not grow
		// when that appears with the first letter. Larger text still makes it taller.
		int vertical = (int)Math.Round(layout.Context!.ToPixels(6));

		edit.SetPaddingRelative(edit.PaddingStart, vertical, edit.PaddingEnd, vertical);
		layout.SetMinimumHeight(0);
		edit.SetMinHeight((int)Math.Round(layout.Context!.ToPixels(48)));
	}
}
