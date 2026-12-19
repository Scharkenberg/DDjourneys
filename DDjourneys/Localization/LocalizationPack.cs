namespace DDjourneys.Localization;

/// <summary>One UI language: its culture code, its name in its own language and its strings.</summary>
public sealed record LocalizationPack(string Code, string DisplayName, IUiStrings Strings);
