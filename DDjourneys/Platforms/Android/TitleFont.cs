using DDjourneys.Support;

namespace DDjourneys.Platforms.Android;

/// <summary>
/// The page title is Shell's native toolbar (a Material toolbar inside each page's fragment), not a label of the
/// app, so the app's font choice never reached it. After every navigation and theme change the toolbars' title
/// views get the semibold face of the chosen font. The walk stops at toolbars and at page content.
/// </summary>
internal static class TitleFont
{
	public static void Attach(Shell shell)
	{
		// Posted: the toolbar of the page just shown sets its title in the same pass.
		shell.Navigated += (_, _) => shell.Dispatcher.DispatchDelayed(TimeSpan.FromMilliseconds(50), Apply);
		Theme.Changed += (_, _) => shell.Dispatcher.Dispatch(Apply);
	}

	private static void Apply()
	{
		try
		{
			if (Platform.CurrentActivity?.Window?.DecorView is not { } root
				|| Microsoft.Maui.Controls.Application.Current?.Handler?.MauiContext?.Services.GetService<IFontManager>() is not { } fonts)
			{
				return;
			}

			(_, string semibold) = FontCatalog.Families(Theme.Font);
			global::Android.Graphics.Typeface? face = fonts.GetTypeface(Microsoft.Maui.Font.OfSize(semibold, 0));

			if (face is not null)
			{
				Walk(root, face);
			}
		}
		catch (Exception ex)
		{
			Core.Diagnostics.DiagnosticLog.Write($"[UI] title font not applied: {ex.Message}");
		}
	}

	private static void Walk(global::Android.Views.View view, global::Android.Graphics.Typeface face)
	{
		if (view is AndroidX.AppCompat.Widget.Toolbar toolbar)
		{
			for (int i = 0; i < toolbar.ChildCount; i++)
			{
				if (toolbar.GetChildAt(i) is global::Android.Widget.TextView text
					&& text.Typeface != face)
				{
					text.Typeface = face;
				}
			}

			return;
		}

		// Never into a page's own content (MAUI's content and layout groups): toolbars live in the shell's fragment
		// layouts above it, and a page's tree is hundreds of views - walked after every navigation, mid-entrance.
		if (view is Microsoft.Maui.Platform.ContentViewGroup or Microsoft.Maui.Platform.LayoutViewGroup)
		{
			return;
		}

		if (view is global::Android.Views.ViewGroup group)
		{
			for (int i = 0; i < group.ChildCount; i++)
			{
				if (group.GetChildAt(i) is { } child)
				{
					Walk(child, face);
				}
			}
		}
	}
}
