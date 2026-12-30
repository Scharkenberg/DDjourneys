using DDjourneys.Core.Diagnostics;
using DDjourneys.Core.Theming;
using DDjourneys.Localization;
using DDjourneys.Support;

namespace DDjourneys.Pages;

/// <summary>Mode, colours, text, spacing and window material. Every choice applies at once.</summary>
public sealed partial class AppearanceViewModel : DisposableViewModel
{
	private readonly LocalizationService _localization = LocalizationService.Current;
	private readonly ChoiceGroup[] _groups;

	public AppearanceViewModel(AppSettings settings)
	{
		Modes = ChoiceGroup.Of(() => Theme.Mode, mode => Apply(() => Theme.SetModeAsync(mode)),
			(Theme.ModeSystem, () => Strings.ThemeSystem), (Theme.ModeLight, () => Strings.ThemeLight),
			(Theme.ModeDark, () => Strings.ThemeDark), (Theme.ModeSun, () => Strings.ThemeSun));

		TextSizes = ChoiceGroup.Of(() => Theme.TextSize, size => Apply(() => Theme.SetTextSizeAsync(size)),
			(TextSizeProfile.NormalId, () => Strings.TextSizeNormal), (TextSizeProfile.LargeId, () => Strings.TextSizeLarge),
			(TextSizeProfile.LargestId, () => Strings.TextSizeLargest));

		Densities = ChoiceGroup.Of(() => Density.Profile.Id, Density.Set,
			(DensityProfile.CompactId, () => Strings.DensityCompact), (DensityProfile.NormalId, () => Strings.DensityNormal),
			(DensityProfile.TouchId, () => Strings.DensityTouch));

		Fonts = ChoiceGroup.Of<string>(() => Theme.Font, font => Apply(() => Theme.SetFontAsync(font)),
			[.. FontCatalog.Ids.Select(id => (id, (Func<string>)(() => FontTitle(id, Strings))))]);

		// The set raises its own event, not the theme's; the group marks the new row itself.
		LineColours = ChoiceGroup.Of(() => ModeColorSets.IdOf(ModeColorSet.Current),
			id => ModeColorSet.Set(Application.Current!, settings, id),
			(ModeColorSets.StandardId, () => Strings.LineColoursStandard),
			(ModeColorSets.DeuteranopiaId, () => Strings.LineColoursDeuteranopia),
			(ModeColorSets.ProtanopiaId, () => Strings.LineColoursProtanopia),
			(ModeColorSets.TritanopiaId, () => Strings.LineColoursTritanopia));

		Materials = ChoiceGroup.Of<string>(() => Material.Id, id => Apply(() => Theme.SetMaterialAsync(id)),
			[.. MaterialProfile.Materials.Where(Material.IsSupported).Select(id => (id, (Func<string>)(() => MaterialTitle(id, Strings))))]);

		MaterialSurfaces = ChoiceGroup.Of(() => Material.Surfaces, id => Apply(() => Theme.SetMaterialSurfacesAsync(id)),
			(MaterialProfile.Backdrop, () => Strings.SurfacesBackdrop), (MaterialProfile.Layered, () => Strings.SurfacesLayered),
			(MaterialProfile.Immersive, () => Strings.SurfacesImmersive));

		_groups = [Modes, TextSizes, Densities, Fonts, LineColours, Materials, MaterialSurfaces];

		Command<string> selectColor = new(id => Apply(() => Theme.SetColorAsync(id)));
		Colors = [.. ColorCatalog.All.Select((set, i) => new ColorChoice(set.Id, i == ColorCatalog.All.Count - 1, selectColor))];

		ListenToLocalization(_localization, Refresh);

		Subscribe(
			() =>
			{
				Theme.Changed += OnThemeChanged;
				Density.Changed += OnThemeChanged;
			},
			() =>
			{
				Theme.Changed -= OnThemeChanged;
				Density.Changed -= OnThemeChanged;
			});
	}

	public ChoiceGroup Modes { get; }

	/// <summary>The app's own text size, on top of the device's.</summary>
	public ChoiceGroup TextSizes { get; }

	public ChoiceGroup Densities { get; }

	public ChoiceGroup Fonts { get; }

	/// <summary>The standard line colours, or a set that stays distinct for a kind of colour vision.</summary>
	public ChoiceGroup LineColours { get; }

	/// <summary>Window materials this device can show (Windows 11); none elsewhere.</summary>
	public ChoiceGroup Materials { get; }

	public ChoiceGroup MaterialSurfaces { get; }

	public List<ColorChoice> Colors { get; }

	/// <summary>Pure black surfaces in dark mode.</summary>
	public bool PureBlack
	{
		get => Theme.PureBlack;
		set
		{
			if (value != Theme.PureBlack) Apply(() => Theme.SetPureBlackAsync(value));
		}
	}

	private SettingsStrings Strings => _localization.CurrentStrings.Settings;

	/// <summary>The current choice in one line, for the settings page.</summary>
	public static string Summary(LocalizationService localization)
	{
		SettingsStrings s = localization.CurrentStrings.Settings;

		string mode =
			Theme.Mode switch
			{
				Theme.ModeLight => s.ThemeLight,
				Theme.ModeDark => s.ThemeDark,
				Theme.ModeSun => s.ThemeSun,
				_ => s.ThemeSystem
			};

		// Only what was chosen: "Default" says nothing in a list.
		return string.Join(" · ", new[]
		{
			mode,
			Theme.ColorId == ColorCatalog.DefaultId ? null : ColorTitle(ColorCatalog.Find(Theme.ColorId), localization),
			Theme.Font == FontCatalog.SystemId ? null : FontTitle(Theme.Font, s)
		}.OfType<string>());
	}

	/// <summary>Re-resolves texts, colour pictures and selection marks.</summary>
	public void Refresh()
	{
		foreach (ChoiceGroup group in _groups) group.Refresh();

		foreach (ColorChoice choice in Colors)
		{
			ColorOption option = ColorCatalog.Find(choice.Id);
			choice.Title = ColorTitle(option, _localization);
			choice.IsSelected = option.Id == Theme.ColorId;
			choice.SetSwatch(ColorCatalog.Resolve(option.Id, Theme.IsDark, Theme.PureBlack));
		}

		OnPropertyChanged(nameof(PureBlack));
	}

	private static string ColorTitle(ColorOption option, LocalizationService localization) =>
		option.Id switch
		{
			ColorCatalog.SystemId => localization.CurrentStrings.Settings.ColorSystem,
			ColorCatalog.SystemSolarizedId => localization.CurrentStrings.Settings.ColorSystemSolarized,
			_ when localization.LanguageCode.StartsWith("de", StringComparison.OrdinalIgnoreCase) => option.NameDe,
			_ when localization.LanguageCode.StartsWith("cs", StringComparison.OrdinalIgnoreCase) => option.NameCs,
			_ => option.Name
		};

	private static string FontTitle(string id, SettingsStrings s) =>
		id switch
		{
			FontCatalog.InterTightId => s.FontInterTight,
			FontCatalog.SystemId => s.FontSystem,
			_ => s.FontOpenSans
		};

	private static string MaterialTitle(string id, SettingsStrings s) =>
		id switch
		{
			MaterialProfile.Mica => s.MaterialMica,
			MaterialProfile.MicaAlt => s.MaterialMicaAlt,
			MaterialProfile.Acrylic => s.MaterialAcrylic,
			_ => s.MaterialNone
		};

	private void OnThemeChanged(object? sender, EventArgs e) => OnUi(Refresh);

	private async void Apply(Func<Task> change)
	{
		try
		{
			await change();
		}
		catch (Exception ex) { DiagnosticLog.Write($"Appearance change failed: {ex}"); }

		Refresh();
	}
}
