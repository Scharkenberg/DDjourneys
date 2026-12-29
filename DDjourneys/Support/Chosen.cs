using DDjourneys.Localization;

namespace DDjourneys.Support;

/// <summary>
/// Tells the system's screen reader which of several is the chosen one (<c>support:Chosen.IsOn="{Binding IsSelected}"</c>):
/// the look says it by a colour or a check only. The element needs a spoken name of its own.
/// </summary>
public static class Chosen
{
	public static readonly BindableProperty IsOnProperty = BindableProperty.CreateAttached("IsOn", typeof(bool?), typeof(Chosen), null,
		propertyChanged: (bindable, old, _) =>
		{
			if (bindable is not VisualElement element) return;

			if (old is null) element.HandlerChanged += (_, _) => Tell(element);
			Tell(element);
		});

	public static bool? GetIsOn(BindableObject b) => (bool?)b.GetValue(IsOnProperty);

	public static void SetIsOn(BindableObject b, bool? v) => b.SetValue(IsOnProperty, v);

	private static void Tell(VisualElement element)
	{
		bool on = GetIsOn(element) == true;
#if ANDROID
		if (element.Handler?.PlatformView is global::Android.Views.View native) native.Selected = on;
#elif IOS
		if (element.Handler?.PlatformView is UIKit.UIView native)
		{
			native.AccessibilityTraits = on ? native.AccessibilityTraits | UIKit.UIAccessibilityTrait.Selected : native.AccessibilityTraits & ~UIKit.UIAccessibilityTrait.Selected;
		}
#elif WINDOWS
		if (element.Handler?.PlatformView is Microsoft.UI.Xaml.FrameworkElement native)
		{
			Microsoft.UI.Xaml.Automation.AutomationProperties.SetItemStatus(native, on ? LocalizationService.Current.CurrentStrings.Common.Selected : string.Empty);
		}
#endif
	}
}
