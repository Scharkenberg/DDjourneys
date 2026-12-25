using System.Windows.Input;
using DDjourneys.Support;

namespace DDjourneys.Pages;

/// <summary>One colour set on the appearance page: its name, a small picture of it and the selection mark.</summary>
public sealed partial class ColorChoice(string id, bool isLast, ICommand select) : ObservableObject
{
	public string Id { get; } = id;

	/// <summary>Selects this set (called with <see cref="Id"/>).</summary>
	public ICommand Select { get; } = select;

	/// <summary>False for the last row of the card (the card's edge is the end).</summary>
	public bool ShowDivider { get; } = !isLast;

	public string Title { get; set => SetProperty(ref field, value); } = string.Empty;

	public bool IsSelected { get; set => SetProperty(ref field, value); }

	public Color Bg { get; private set => SetProperty(ref field, value); } = Colors.Transparent;

	public Color Raised { get; private set => SetProperty(ref field, value); } = Colors.Transparent;

	public Color Outline { get; private set => SetProperty(ref field, value); } = Colors.Transparent;

	public Color Accent { get; private set => SetProperty(ref field, value); } = Colors.Transparent;

	public void SetSwatch(IReadOnlyDictionary<string, Color> palette)
	{
		Bg = palette["Bg"];
		Raised = palette["Raised"];
		Outline = palette["Outline"];
		Accent = palette["Accent"];
	}
}
