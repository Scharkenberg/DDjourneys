using DDjourneys.Core.Theming;
using DDjourneys.Platforms.Windows.LiveJourney;
using DDjourneys.Support;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using ICompositionSupportsSystemBackdrop = Microsoft.UI.Composition.ICompositionSupportsSystemBackdrop;
using MauiColor = Microsoft.Maui.Graphics.Color;
using WinColor = global::Windows.UI.Color;

namespace DDjourneys.Platforms.Windows;

/// <summary>
/// Mica, Mica Alt or desktop Acrylic with the palette's tint and the strength of <see cref="MaterialProfile.Look"/>; the
/// built-in backdrops know neither. Set properties switch the controllers' own light/dark handling off, so
/// <see cref="Restyle"/> follows every change of the palette.
/// </summary>
internal sealed partial class PaletteBackdrop(string material) : SystemBackdrop
{
	private MicaController? _mica;
	private DesktopAcrylicController? _acrylic;

	/// <summary>One of <see cref="MaterialProfile.Mica"/>, <see cref="MaterialProfile.MicaAlt"/>, <see cref="MaterialProfile.Acrylic"/>.</summary>
	public string Material { get; } = material;

	protected override void OnTargetConnected(ICompositionSupportsSystemBackdrop connectedTarget, XamlRoot xamlRoot)
	{
		base.OnTargetConnected(connectedTarget, xamlRoot);

		SystemBackdropConfiguration configuration = GetDefaultSystemBackdropConfiguration(connectedTarget, xamlRoot);

		if (Material == MaterialProfile.Acrylic)
		{
			_acrylic = new DesktopAcrylicController();
			Style();
			_acrylic.SetSystemBackdropConfiguration(configuration);
			_acrylic.AddSystemBackdropTarget(connectedTarget);
		}
		else
		{
			_mica = new MicaController();
			Style();
			_mica.SetSystemBackdropConfiguration(configuration);
			_mica.AddSystemBackdropTarget(connectedTarget);
		}
	}

	/// <summary>Not passed on: the base call fails with E_UNEXPECTED on every activation. The controllers hold the object that changed.</summary>
	protected override void OnDefaultSystemBackdropConfigurationChanged(ICompositionSupportsSystemBackdrop target, XamlRoot xamlRoot)
	{
	}

	protected override void OnTargetDisconnected(ICompositionSupportsSystemBackdrop disconnectedTarget)
	{
		base.OnTargetDisconnected(disconnectedTarget);

		if (_mica is { } mica)
		{
			mica.RemoveSystemBackdropTarget(disconnectedTarget);
			mica.Dispose();
			_mica = null;
		}

		if (_acrylic is { } acrylic)
		{
			acrylic.RemoveSystemBackdropTarget(disconnectedTarget);
			acrylic.Dispose();
			_acrylic = null;
		}
	}

	/// <summary>Reads palette and reach again (a theme, colour set or level changed).</summary>
	public void Restyle()
	{
		try
		{
			Style();
		}
		catch (Exception ex)
		{
			WindowsTrace.Write("Styling the window material failed", ex);
		}
	}

	private void Style()
	{
		bool dark = Theme.IsDark;
		BackdropLook look = MaterialProfile.Look(Material, Support.Material.Surfaces, dark);

		MauiColor background = Theme.BarColor;
		MauiColor accent = Theme.ColorOf("Accent", background);

		WinColor tint = ToWin(MaterialProfile.Tint(ToRgb(background), ToRgb(accent), look.AccentMix));
		WinColor fallback = ToWin(MaterialProfile.Tint(ToRgb(background), ToRgb(accent), look.AccentMix * 0.5));

		if (_mica is { } mica)
		{
			mica.Kind = Material == MaterialProfile.MicaAlt ? MicaKind.BaseAlt : MicaKind.Base;
			mica.TintColor = tint;
			mica.TintOpacity = (float)look.TintOpacity;
			mica.LuminosityOpacity = (float)look.LuminosityOpacity;
			mica.FallbackColor = fallback;
		}

		if (_acrylic is { } acrylic)
		{
			// The thin variant at the levels that are meant to show a lot.
			acrylic.Kind = Support.Material.Surfaces == MaterialProfile.Backdrop ? DesktopAcrylicKind.Base : DesktopAcrylicKind.Thin;
			acrylic.TintColor = tint;
			acrylic.TintOpacity = (float)look.TintOpacity;
			acrylic.LuminosityOpacity = (float)look.LuminosityOpacity;
			acrylic.FallbackColor = fallback;
		}
	}

	private static Rgb ToRgb(MauiColor color) =>
		new((byte)Math.Round(color.Red * 255), (byte)Math.Round(color.Green * 255), (byte)Math.Round(color.Blue * 255));

	private static WinColor ToWin(Rgb color) => WinColor.FromArgb(255, color.R, color.G, color.B);
}
