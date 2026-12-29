using DDjourneys.Core.Theming;
using DDjourneys.Platforms.Windows.LiveJourney;
using DDjourneys.Support;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Application = Microsoft.UI.Xaml.Application;
using ResourceDictionary = Microsoft.UI.Xaml.ResourceDictionary;
using SolidColorBrush = Microsoft.UI.Xaml.Media.SolidColorBrush;
using Thickness = Microsoft.UI.Xaml.Thickness;
using Window = Microsoft.UI.Xaml.Window;
using WinColor = global::Windows.UI.Color;

namespace DDjourneys.Platforms.Windows;

/// <summary>
/// Windows 11 materials for the app window (https://learn.microsoft.com/windows/apps/develop/ui/system-backdrops): one
/// backdrop behind everything, visible where the layers above it are transparent (<see cref="Material"/>), the title bar
/// on the same surface. The system falls back to a solid colour by itself (transparency off, battery saver).
/// </summary>
internal static class WindowsMaterial
{
	public static bool IsSupported(string id)
	{
		try
		{
			return id switch
			{
				MaterialProfile.Mica or MaterialProfile.MicaAlt => MicaController.IsSupported(),
				MaterialProfile.Acrylic => DesktopAcrylicController.IsSupported(),
				_ => true
			};
		}
		catch (Exception ex)
		{
			WindowsTrace.Write($"Material support check failed for {id}", ex);

			return false;
		}
	}

	/// <summary>
	/// Once, early: WinUI's page and navigation backgrounds are opaque brushes that would hide the backdrop. MAUI pages
	/// paint their own, so nothing is lost without a material.
	/// </summary>
	public static void Prepare()
	{
		try
		{
			ResourceDictionary resources = Application.Current.Resources;
			var clear = new SolidColorBrush(Microsoft.UI.Colors.Transparent);

			foreach (string key in new[]
			{
				"ApplicationPageBackgroundThemeBrush",
				"NavigationViewContentBackground",
				"NavigationViewContentGridBorderBrush",
				"NavigationViewDefaultPaneBackground",
				"NavigationViewExpandedPaneBackground",
				"NavigationViewTopPaneBackground"
			})
			{
				resources[key] = clear;
			}

			resources["NavigationViewContentGridBorderThickness"] = new Thickness(0);
		}
		catch (Exception ex)
		{
			WindowsTrace.Write("Preparing the window material failed", ex);
		}
	}

	/// <summary>Gives a new window the material, and again whenever theme or material change, until it closes.</summary>
	public static void Attach(Window window)
	{
		EventHandler refresh = (_, _) =>
		{
			if (window.DispatcherQueue.HasThreadAccess) Apply(window);
			else window.DispatcherQueue.TryEnqueue(() => Apply(window));
		};

		Theme.Changed += refresh;
		Support.Material.Changed += refresh;

		window.Closed += (_, _) =>
		{
			Theme.Changed -= refresh;
			Support.Material.Changed -= refresh;
		};

		// The content may not exist yet when MAUI attaches the handler.
		window.Activated += OnFirstActivated;

		Apply(window);
	}

	private static void OnFirstActivated(object sender, WindowActivatedEventArgs args)
	{
		var window = (Window)sender;

		window.Activated -= OnFirstActivated;
		Apply(window);
	}

	private static void Apply(Window window)
	{
		try
		{
			string material = Support.Material.Effective;

			// The same kind is only styled again: a new controller flickers.
			if (material == MaterialProfile.None)
			{
				if (window.SystemBackdrop is not null)
				{
					window.SystemBackdrop = null;
				}
			}
			else if (window.SystemBackdrop is PaletteBackdrop running
				&& string.Equals(running.Material, material, StringComparison.Ordinal))
			{
				running.Restyle();
			}
			else
			{
				window.SystemBackdrop = new PaletteBackdrop(material);
			}

			// The backdrop reads the light/dark theme of the content: the app's mode, not the OS's.
			if (window.Content is FrameworkElement root)
			{
				ElementTheme wanted = Theme.IsDark ? ElementTheme.Dark : ElementTheme.Light;

				if (root.RequestedTheme != wanted)
				{
					root.RequestedTheme = wanted;
				}
			}

			StyleTitleBar(window, material != MaterialProfile.None);
		}
		catch (Exception ex)
		{
			WindowsTrace.Write("Applying the window material failed", ex);
		}
	}

	private static void StyleTitleBar(Window window, bool materialShown)
	{
		if (!AppWindowTitleBar.IsCustomizationSupported()) return;

		AppWindowTitleBar bar = window.AppWindow.TitleBar;

		Microsoft.Maui.Graphics.Color ink = Theme.ColorOf("Ink", Microsoft.Maui.Graphics.Colors.Black);
		Microsoft.Maui.Graphics.Color muted = Theme.ColorOf("InkMuted", ink);
		Microsoft.Maui.Graphics.Color background = Theme.BarColor;
		Microsoft.Maui.Graphics.Color accent = Theme.ColorOf("Accent", background);

		// With a material the title bar shows it; without, it wears the palette (not the OS theme).
		WinColor? fill = materialShown ? null : ToWin(background);

		bar.BackgroundColor = fill;
		bar.InactiveBackgroundColor = fill;

		WinColor clear = WinColor.FromArgb(0, 0, 0, 0);

		bar.ButtonBackgroundColor = clear;
		bar.ButtonInactiveBackgroundColor = clear;
		bar.ButtonForegroundColor = ToWin(ink);
		bar.ButtonInactiveForegroundColor = ToWin(muted);
		// Without a material the hover wears a wash of the ink: the background over itself showed no hover at all.
		bar.ButtonHoverBackgroundColor = ToWin(materialShown ? accent : ink, materialShown ? 0.22f : 0.10f);
		bar.ButtonHoverForegroundColor = ToWin(ink);
		bar.ButtonPressedBackgroundColor = ToWin(materialShown ? accent : ink, materialShown ? 0.34f : 0.18f);
		bar.ButtonPressedForegroundColor = ToWin(ink);

		if (!materialShown)
		{
			bar.ForegroundColor = ToWin(ink);
			bar.InactiveForegroundColor = ToWin(muted);
		}
		else
		{
			bar.ForegroundColor = null;
			bar.InactiveForegroundColor = null;
		}
	}

	private static WinColor ToWin(Microsoft.Maui.Graphics.Color color, float? alpha = null) =>
		WinColor.FromArgb((byte)Math.Round((alpha ?? color.Alpha) * 255), (byte)Math.Round(color.Red * 255),
			(byte)Math.Round(color.Green * 255), (byte)Math.Round(color.Blue * 255));
}
