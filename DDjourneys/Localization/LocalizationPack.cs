namespace DDjourneys.Localization;

/// <summary>One UI language: its culture code, its name in its own language and its strings, made when it is first shown.</summary>
public sealed class LocalizationPack(string code, string displayName, Func<IUiStrings> create)
{
	public string Code { get; } = code;

	public string DisplayName { get; } = displayName;

	public IUiStrings Strings => field ??= create();
}
