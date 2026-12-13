using DDjourneys.Support;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace DDjourneys.Platforms.Windows;

/// <summary>
/// The page title in the window's header is MAUI's native toolbar (<c>MauiToolbar</c>: a TextBlock named "title"
/// inside the Border "textBlockBorder"), not a label of the app, so the app's font choice never reached it. It is
/// set here from the semibold face of the chosen font, after every navigation (the toolbar may be new) and on
/// every theme change (the font is part of it). The title is also centred vertically in its row (see Style).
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

			// The toolbar found once is asked directly; the window is searched only while there is none (or a new one).
			if (_title is not null && _title.TryGetTarget(out TextBlock? known) && known.IsLoaded)
			{
				Style(known, family);
				return;
			}

			_title = null;

			if (Find(root) is { } title)
			{
				_title = new WeakReference<TextBlock>(title);
				Style(title, family);
			}
		}
		catch (Exception ex)
		{
			Core.Diagnostics.DiagnosticLog.Write($"[UI] title font not applied: {ex.Message}");
		}
	}

	private static WeakReference<TextBlock>? _title;
	private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Microsoft.UI.Xaml.Controls.Border, object> Centred = [];

	private static void Style(TextBlock title, FontFamily family)
	{
		if (!ReferenceEquals(title.FontFamily, family))
		{
			title.FontFamily = family;
		}

		// MauiToolbar pins this border to the TOP and gives it the back button's height only while a back button
		// shows; on a page without one the title sat at the top of the header row. MAUI sets Top again whenever it
		// places the toolbar (RootNavigationView.UpdateToolbarPlacement), at times after this ran - so the border is
		// watched, and centred whenever anything moves it.
		if (title.Parent is not Microsoft.UI.Xaml.Controls.Border border)
		{
			return;
		}

		border.VerticalAlignment = Microsoft.UI.Xaml.VerticalAlignment.Center;

		if (Centred.TryAdd(border, border))
		{
			border.RegisterPropertyChangedCallback(
				FrameworkElement.VerticalAlignmentProperty,
				static (sender, _) =>
				{
					if (sender is FrameworkElement { VerticalAlignment: not Microsoft.UI.Xaml.VerticalAlignment.Center } moved)
					{
						moved.VerticalAlignment = Microsoft.UI.Xaml.VerticalAlignment.Center;
					}
				});
		}
	}

	private static TextBlock? Find(DependencyObject element)
	{
		if (element is TextBlock { Name: "title", Parent: Microsoft.UI.Xaml.Controls.Border { Name: "textBlockBorder" } } title)
		{
			return title;
		}

		int count = VisualTreeHelper.GetChildrenCount(element);

		for (int i = 0; i < count; i++)
		{
			if (Find(VisualTreeHelper.GetChild(element, i)) is { } found)
			{
				return found;
			}
		}

		return null;
	}
}
