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

	/// <summary>Group by group, so that Native AOT (iOS) sees which types are asked by name and keeps their properties.</summary>
	private string Find()
	{
		IUiStrings strings = LocalizationService.Current.CurrentStrings;
		int dot = _key.IndexOf('.');
		string name = _key[(dot + 1)..];

		string? text = _key[..Math.Max(dot, 0)] switch
		{
			"Common" => In(strings.Common, name),
			"Plan" => In(strings.Plan, name),
			"PlaceSearch" => In(strings.PlaceSearch, name),
			"Departures" => In(strings.Departures, name),
			"Disruptions" => In(strings.Disruptions, name),
			"Extras" => In(strings.Extras, name),
			"Results" => In(strings.Results, name),
			"Journey" => In(strings.Journey, name),
			"Tracking" => In(strings.Tracking, name),
			"Expert" => In(strings.Expert, name),
			"Provider" => In(strings.Provider, name),
			"Routing" => In(strings.Routing, name),
			"Settings" => In(strings.Settings, name),
			"Transport" => In(strings.Transport, name),
			"Widgets" => In(strings.Widgets, name),
			"Shell" => In(strings.Shell, name),
			"Ticket" => In(strings.Ticket, name),
			"WatchedLines" => In(strings.WatchedLines, name),
			_ => null
		};

		return text ?? _key;
	}

	private static string? In<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties)] T>(T group, string name) =>
		typeof(T).GetProperty(name)?.GetValue(group) as string;

	private void OnLanguageChanged(object? sender, PropertyChangedEventArgs e)
	{
		if (e.PropertyName is { Length: > 0 }) return;

		_text = null;
		PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Text)));
	}
}
