#if IOS
using CoreText;
using UIKit;
#endif
using Microsoft.Maui.Handlers;

namespace DDjourneys.Support;

/// <summary>
/// Digits of one width (the font's tabular figures) for times that stand in a column: "10:10" is as wide as "09:59",
/// so the note behind it starts at the same place on every row. A font without them keeps its own digits.
/// </summary>
public static class Digits
{
	private const string Key = "TabularDigits";

	public static readonly BindableProperty TabularProperty = BindableProperty.CreateAttached("Tabular", typeof(bool), typeof(Digits), false,
		propertyChanged: (label, _, value) => { if ((label as Label)?.Handler is ILabelHandler handler) Apply(handler, (bool)value); });

	public static bool GetTabular(BindableObject view) => (bool)view.GetValue(TabularProperty);

	public static void SetTabular(BindableObject view, bool value) => view.SetValue(TabularProperty, value);

	/// <summary>Called once at start: a label that wants them gets them when its handler connects (the others cost one read).</summary>
	public static void Install()
	{
		LabelHandler.Mapper.AppendToMapping(Key, Map);
#if IOS
		// The digits are a feature of the font itself there: every new font (size, weight) needs them again.
		LabelHandler.Mapper.AppendToMapping(nameof(ITextStyle.Font), Map);
#endif
	}

	private static void Map(ILabelHandler handler, ILabel label)
	{
		if (label is BindableObject view && GetTabular(view)) Apply(handler, true);
	}

	private static void Apply(ILabelHandler handler, bool tabular)
	{
#if ANDROID
		handler.PlatformView.FontFeatureSettings = tabular ? "tnum" : null;
#elif WINDOWS
		Microsoft.UI.Xaml.Documents.Typography.SetNumeralAlignment(handler.PlatformView,
			tabular ? Microsoft.UI.Xaml.FontNumeralAlignment.Tabular : Microsoft.UI.Xaml.FontNumeralAlignment.Normal);
#elif IOS
		if (!tabular || handler.PlatformView.Font is not { } font) return;

		var digits = new UIFontAttributes(new UIFontFeature(CTFontFeatureNumberSpacing.Selector.MonospacedNumbers));

		// Size 0 keeps the size of the descriptor.
		handler.PlatformView.Font = UIFont.FromDescriptor(font.FontDescriptor.CreateWithAttributes(digits), 0) ?? font;
#endif
	}
}
