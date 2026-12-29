namespace DDjourneys.Support;

/// <summary>
/// One hand-tuned palette: exactly twelve colours in the order of <see cref="ThemeCatalog.Keys"/>. Theme.cs turns it
/// into a ResourceDictionary (plus the brush twins), so adding a theme means adding one line to the catalog.
/// </summary>
public sealed record ThemeDef(string Id, string Name, bool IsDark, string[] Colours)
{
	/// <summary>Read when it is first asked for: a start needs one palette, not all of them.</summary>
	public IReadOnlyDictionary<string, Color> Palette => field ??=
		ThemeCatalog.Keys.Zip(Colours).ToDictionary(pair => pair.First, pair => Color.FromArgb(pair.Second));
}

/// <summary>
/// All themes. Every palette of the added themes was checked offline:
/// text contrast (Ink 7:1, muted ink, accent and status colours 4.5:1 on Bg and Surface,
/// the accent also on Raised and AccentSoft, the delay colour on Raised; outlines 3:1) and, for the colour-vision-safe sets, a minimum perceptual distance
/// (CIE76 dE 18) between the on-time, delay and cancelled colours as seen with
/// protanopia, deuteranopia and tritanopia (Machado 2009 simulation).
/// Status is also always spelled out as text, so colour is never the only cue.
/// Pure black is derived (<see cref="ColorCatalog.Resolve"/>).
/// </summary>
public static class ThemeCatalog
{
	internal static readonly string[] Keys =
	[
		"Bg", "Surface", "Raised", "Outline", "Ink", "InkMuted",
		"Accent", "OnAccent", "AccentSoft", "OnTime", "Delay", "Cancelled"];

	public static IReadOnlyList<ThemeDef> All { get; } =
	(List<ThemeDef>)[
		new("light", "Light", false, ["#F2F4F5", "#FFFFFF", "#DFE6E9", "#B4C1C7", "#0F1A1F", "#4A5960", "#0B6E8A", "#FFFFFF", "#D3E9F0", "#15803D", "#955800", "#B91C1C"]),
		new("dark", "Dark", true, ["#0C1418", "#16232A", "#23343E", "#456070", "#E9EFF1", "#A2B3BC", "#5CC0DA", "#06222B", "#1B3E4A", "#4ADE80", "#FFC94D", "#F87171"]),
		new("nord", "Nord", true, ["#242933", "#2E3440", "#3B4252", "#74839E", "#ECEFF4", "#AEBBD0", "#88C0D0", "#1B2330", "#34495A", "#A3BE8C", "#EBCB8B", "#E5848C"]),
		new("dracula", "Dracula", true, ["#1B1D29", "#282A3A", "#3A3D54", "#7A7FA6", "#F8F8F2", "#B6B9D6", "#BF96F9", "#1B1330", "#3E3560", "#5BE584", "#FFB86C", "#FF7B9C"]),
		new("forest", "Forest", true, ["#0F1A14", "#17261D", "#223A2B", "#4F7A5E", "#E6F2E8", "#A5BDAA", "#7BD389", "#08210F", "#1F4A2E", "#C6F068", "#F2C14E", "#F28B82"]),
		new("ember", "Ember", true, ["#1A1210", "#271A16", "#3A2822", "#8E6252", "#F6EAE4", "#C4A99E", "#FF9F5A", "#2B1204", "#4D2E1E", "#7FD6A4", "#FFD166", "#FF7A8A"]),
		new("midnight", "Midnight", true, ["#0B1026", "#131A38", "#1F2850", "#5668B0", "#E8ECFF", "#A9B4E0", "#7FA6FF", "#071033", "#1E2C66", "#6EE7B7", "#FFD166", "#FF8A9B"]),
		new("graphite", "Graphite", true, ["#121212", "#1C1C1C", "#2A2A2A", "#6A6A6A", "#EDEDED", "#A8A8A8", "#D9D9D9", "#151515", "#383838", "#8FD19E", "#E8C468", "#F08A8A"]),
		new("okabe-dark", "Red-green safe Dark", true, ["#0E141A", "#17212B", "#243342", "#5E7A94", "#EEF3F7", "#A9BAC8", "#56B4E9", "#06202E", "#17405A", "#56B4E9", "#F0E442", "#D9609A"]),
		new("tritan-dark", "Blue-yellow safe Dark", true, ["#101416", "#1A2124", "#273136", "#5F7A80", "#F0F4F5", "#ADBDC2", "#3DD6D0", "#04201F", "#173F40", "#3DD6D0", "#FFA24D", "#FF6B8B"]),
		new("contrast-dark", "High Contrast Dark", true, ["#000000", "#000000", "#1C1C1C", "#FFFFFF", "#FFFFFF", "#E6E6E6", "#FFD400", "#000000", "#332B00", "#5CE1FF", "#FFB347", "#FF8080"]),
		new("rose", "Rosé", false, ["#FBF1F3", "#FFFFFF", "#F3DDE2", "#A86F7E", "#2A1419", "#6B4A53", "#B0295A", "#FFFFFF", "#F9D6E0", "#1F7A45", "#8F5200", "#B3261E"]),
		new("solarized-light", "Solarized Light", false, ["#FDF6E3", "#FFFBF0", "#EEE8D5", "#8A836D", "#1F3A44", "#52686F", "#5257A8", "#FFFFFF", "#E2E2F4", "#5C7A00", "#915E00", "#C0392B"]),
		new("sand", "Sand", false, ["#F4EFE6", "#FFFFFF", "#E6DDCB", "#8F8060", "#241F14", "#5C523C", "#7A5230", "#FFFFFF", "#EEDCC8", "#1B6B3A", "#875800", "#A82A2A"]),
		new("okabe-light", "Red-green safe Light", false, ["#F3F6F9", "#FFFFFF", "#E1E8EE", "#6A7F92", "#0E1A24", "#43566A", "#006BA7", "#FFFFFF", "#D5E8F5", "#0072B2", "#8A5A00", "#B3125F"]),
		new("tritan-light", "Blue-yellow safe Light", false, ["#F4F7F7", "#FFFFFF", "#E0E9EA", "#6A8486", "#101A1C", "#445B5E", "#007378", "#FFFFFF", "#D2ECEC", "#00757A", "#9A4A00", "#B0123F"]),
		new("contrast-light", "High Contrast Light", false, ["#FFFFFF", "#FFFFFF", "#E8E8E8", "#000000", "#000000", "#262626", "#0033CC", "#FFFFFF", "#DDE6FF", "#0050B3", "#6B4E00", "#B00057"]),
		new("mint", "Mint", false, ["#EEF8F3", "#FFFFFF", "#D7EDE2", "#648F7B", "#0E2219", "#3F5F50", "#0A754F", "#FFFFFF", "#CDEBDD", "#1B6E2E", "#8A5200", "#B3261E"]),
		new("mint-solarized", "Mint Solarized", false, ["#E8F0D4", "#F6FAE8", "#D6E2B8", "#7A8A52", "#1E2A12", "#475A33", "#2E6B1F", "#FFFFFF", "#D3E4B8", "#1B6E2E", "#8A5200", "#B3261E"]),
		new("lavender", "Lavender", false, ["#F4F0FC", "#FFFFFF", "#E4DBF6", "#8872B8", "#1C1233", "#54476F", "#6A3AD0", "#FFFFFF", "#E3D8FA", "#1F7A45", "#8C5100", "#B3203C"]),
		new("lavender-solarized", "Lavender Solarized", false, ["#DFDCEE", "#EEECF7", "#CDC9E4", "#6F6A9E", "#17152E", "#45426B", "#3B36B5", "#FFFFFF", "#CFCBF0", "#176B34", "#7F4A00", "#A8203B"]),
		new("citrus", "Citrus", false, ["#FFF8E6", "#FFFFFF", "#F6E7BC", "#A98A2E", "#2B2100", "#64561F", "#A64E00", "#FFFFFF", "#FFE2B8", "#2F6F1E", "#7A5A00", "#B3261E"]),
		new("citrus-solarized", "Citrus Solarized", false, ["#F6EFC2", "#FCF9E0", "#E9E0A0", "#8F8030", "#2A2000", "#5A4B10", "#845A00", "#FFFFFF", "#EEDFA0", "#2F6F1E", "#7A4A00", "#A8261E"]),
		new("sky", "Sky", false, ["#EDF6FE", "#FFFFFF", "#D5E8F9", "#6589B0", "#0B1D33", "#3E5A78", "#0B61C2", "#FFFFFF", "#CFE3F8", "#137A4B", "#8F5600", "#B3261E"]),
		new("sky-solarized", "Sky Solarized", false, ["#DCE9E7", "#EEF6F4", "#C3D8D4", "#4F7C77", "#0C2528", "#355659", "#1F4E8C", "#FFFFFF", "#C3D6EC", "#146B3D", "#7F4E00", "#A8201A"]),
		new("coral", "Coral", false, ["#FFF1EE", "#FFFFFF", "#FADAD3", "#B5766A", "#2D130E", "#6E463E", "#B63720", "#FFFFFF", "#FFD9D1", "#1D7A4A", "#8A5200", "#8F1D2C"]),
		new("coral-solarized", "Coral Solarized", false, ["#F2DFCC", "#FBF0E2", "#E6CAAD", "#96704A", "#2E1A0A", "#5F4126", "#8F4107", "#FFFFFF", "#F1D2B4", "#1A6B3F", "#7F4A00", "#8F1D2C"]),
		new("orchid", "Orchid", false, ["#FBEFFB", "#FFFFFF", "#F1D8F2", "#A56AA8", "#2A1030", "#6B4470", "#A21CAF", "#FFFFFF", "#F5D0FA", "#1D7A4A", "#8A5200", "#B3261E"]),
		new("orchid-solarized", "Orchid Solarized", false, ["#F1DFE6", "#FAEFF3", "#E5C6D2", "#94596F", "#2E1220", "#603B4E", "#7E2A8E", "#FFFFFF", "#E8CDEE", "#1A6B3F", "#7F4A00", "#A8201A"]),
		new("cyber", "Cyber", true, ["#070B12", "#0E1622", "#182436", "#5A7FA3", "#EAF6FF", "#9FB5CC", "#B6FF3B", "#0A1200", "#2A3D0A", "#3DFFA2", "#FFC23D", "#FF5D8F"]),
		new("synthwave", "Synthwave", true, ["#140A24", "#1E1035", "#2E1A52", "#8A5BD0", "#FDF0FF", "#C9B3E6", "#FF5DDB", "#2A0020", "#5A1A5C", "#46F0C8", "#FFB347", "#FF6B6B"]),
		new("gruvbox", "Gruvbox", true, ["#1D2021", "#282828", "#3C3836", "#7C6F64", "#FBF1C7", "#BDAE93", "#FABD2F", "#282828", "#4A3F1E", "#B8BB26", "#FE8019", "#FB6A5A"]),
		new("dusk", "Dusk", true, ["#191724", "#1F1D2E", "#2A2740", "#6E6A86", "#E0DEF4", "#A9A5C6", "#EBBCBA", "#2A1620", "#47334A", "#9CCFD8", "#F6C177", "#EB6F92"]),
		new("graphite-light", "Graphite Light", false, ["#F3F3F3", "#FFFFFF", "#E4E4E4", "#8C8C8C", "#141414", "#525252", "#2E2E2E", "#FFFFFF", "#E0E0E0", "#1B6B3A", "#8A5200", "#B3261E"])];
}
