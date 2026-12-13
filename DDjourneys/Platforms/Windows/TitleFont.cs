using DDjourneys.Support;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace DDjourneys.Platforms.Windows;

/// <summary>
/// The page title in the window's header is MAUI's native toolbar (<c>MauiToolbar</c>: a TextBlock named "title"
/// inside the Border "textBlockBorder"), not a label of the app, so the app's font choice never reached it. It is
/// set here from the semibold face of the chosen font, after every navigation (the toolbar may be new) and on
/// every theme change (the font is part of it). The title is also centred vertically in its row (see Walk).
/// </summary>
internal static class TitleFont
{
	public static void Attach(Shell shell)
	{
		shell.Navigated += (_, _) => shell.Dispatcher.Dispatch(Apply);
		Theme.Changed += (_, _) => shell.Dispatcher.Dispatch(Apply);
	}

	private static void Apply()
	{
		try
		{
			if (Microsoft.Maui.Controls.Application.Current?.Windows is not { Count: > 0 } windows
				|| windows[0].Handler?.PlatformView is not Microsoft.UI.Xaml.Window window
				|| window.Content is not DependencyObject root
				|| windows[0].Handler?.MauiContext?.Services.GetService<IFontManager>() is not { } fonts)
			{
				return;
			}

			(_, string semibold) = FontCatalog.Families(Theme.Font);
			FontFamily family = fonts.GetFontFamily(Microsoft.Maui.Font.OfSize(semibold, 0));

			Walk(root, family);
		}
		catch (Exception ex)
		{
			Core.Diagnostics.DiagnosticLog.Write($"[UI] title font not applied: {ex.Message}");
		}
	}

	private static void Walk(DependencyObject element, FontFamily family)
	{
		if (element is TextBlock { Name: "title", Parent: Microsoft.UI.Xaml.Controls.Border { Name: "textBlockBorder" } border } title)
		{
			if (!ReferenceEquals(title.FontFamily, family))
			{
				title.FontFamily = family;
			}

			// MauiToolbar pins this border to the TOP and gives it the back button's height only while a back button
			// shows; on a page without one the title sat at the top of the header row. Centred, it lines up either way.
			if (border.VerticalAlignment != VerticalAlignment.Center)
			{
				border.VerticalAlignment = VerticalAlignment.Center;
			}

			return;
		}

		int count = VisualTreeHelper.GetChildrenCount(element);

		for (int i = 0; i < count; i++)
		{
			Walk(VisualTreeHelper.GetChild(element, i), family);
		}
	}
}
