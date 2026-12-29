using Microsoft.UI.Input;
using Microsoft.UI.Xaml.Controls;
using Windows.System;
using Windows.UI.Core;
using AutomationProperties = Microsoft.UI.Xaml.Automation.AutomationProperties;
using Label = Microsoft.Maui.Controls.Label;

namespace DDjourneys.Platforms.Windows;

/// <summary>
/// Tappable rows by keyboard: Tab reaches them, Enter and Space tap them. MAUI does this for a <c>Border</c> only, and most
/// rows are grids and stacks. A row without a spoken name of its own is called by its texts.
/// </summary>
internal static class KeyPress
{
	public static void Install(View view)
	{
		if (view is Microsoft.Maui.Controls.Border || view.Handler?.PlatformView is not Panel native || !TapsOf(view).Any()) return;

		native.IsTabStop = true;
		native.UseSystemFocusVisuals = true;

		native.GotFocus += (_, e) =>
		{
			if (ReferenceEquals(e.OriginalSource, native) && string.IsNullOrEmpty(SemanticProperties.GetDescription(view)))
			{
				AutomationProperties.SetName(native, string.Join(", ", TextsOf(view)));
			}
		};

		native.KeyDown += (_, e) =>
		{
			// Only the row itself, once per press, and no shortcuts (Alt+Space is the window's menu).
			if (e.Key is not (VirtualKey.Enter or VirtualKey.Space) || !ReferenceEquals(e.OriginalSource, native) || e.KeyStatus.WasKeyDown
				|| IsDown(VirtualKey.Control) || IsDown(VirtualKey.Shift) || IsDown(VirtualKey.Menu) || !view.IsEnabled || view.InputTransparent)
			{
				return;
			}

			e.Handled = true;

			foreach (TapGestureRecognizer tap in TapsOf(view).ToArray()) tap.SendTapped(view, static _ => Point.Zero);
		};
	}

	private static IEnumerable<TapGestureRecognizer> TapsOf(View view) =>
		view.GestureRecognizers.OfType<TapGestureRecognizer>().Where(static tap => tap.NumberOfTapsRequired == 1);

	private static bool IsDown(VirtualKey key) => InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(CoreVirtualKeyStates.Down);

	private static IEnumerable<string> TextsOf(IVisualTreeElement element)
	{
		if (element is VisualElement { IsVisible: false }) yield break;

		if (element is Label { Text.Length: > 0 } label) yield return label.Text;

		foreach (IVisualTreeElement child in element.GetVisualChildren())
		{
			foreach (string text in TextsOf(child)) yield return text;
		}
	}
}
