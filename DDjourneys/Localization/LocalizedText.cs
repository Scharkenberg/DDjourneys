using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;

namespace DDjourneys.Localization;

/// <summary>
/// One text of the current language as something to bind to, shared by every place that shows it: the key is looked up once
/// per language, not once per binding (a page has a hundred of them).
/// </summary>
public sealed partial class LocalizedText : INotifyPropertyChanged
{
	private static readonly ConcurrentDictionary<string, LocalizedText> All = new(StringComparer.Ordinal);

	private readonly string _key;
	private string? _text;

	private LocalizedText(string key)
	{
		_key = key;
		LocalizationService.Current.PropertyChanged += OnLanguageChanged;
	}

	public event PropertyChangedEventHandler? PropertyChanged;

	public string Text => _text ??= Find();

	/// <param name="key">"Group.Name" of <see cref="IUiStrings"/> (checked by <c>tools/check.py</c>).</param>
	public static LocalizedText Of(string key) => All.GetOrAdd(key, static key => new LocalizedText(key));

	[UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "The app's own assembly is not trimmed, and check.py knows every key.")]
	private string Find()
	{
		object? value = LocalizationService.Current.CurrentStrings;

		foreach (string part in _key.Split('.')) value = value?.GetType().GetProperty(part)?.GetValue(value);

		return value as string ?? _key;
	}

	private void OnLanguageChanged(object? sender, PropertyChangedEventArgs e)
	{
		if (e.PropertyName is { Length: > 0 }) return;

		_text = null;
		PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Text)));
	}
}
