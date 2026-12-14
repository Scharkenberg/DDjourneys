using System.Windows.Input;
using DDjourneys.Support;

namespace DDjourneys.Pages;

/// <summary>One row of the appearance page: a localized title, a description, an optional colour swatch and the selection mark.</summary>
public sealed partial class AppearanceChoice(string id, ICommand select) : ObservableObject
{

	public string Id { get; } = id;

	/// <summary>Selects this row (the card's command, called with <see cref="Id"/>).</summary>
	public ICommand Select { get; } = select;

	/// <summary>False for the last row of its card (the card's edge is the end).</summary>
	public bool ShowDivider { get; set; } = true;

	public string Title
	{
		get;
		set => SetProperty(ref field, value);
	} = string.Empty;

	public string Description
	{
		get;
		set => SetProperty(ref field, value);
	} = string.Empty;

	public bool IsSelected
	{
		get;
		set => SetProperty(ref field, value);
	}

	public Color Bg
	{
		get;
		private set => SetProperty(ref field, value);
	} = Colors.Transparent;

	public Color Raised
	{
		get;
		private set => SetProperty(ref field, value);
	} = Colors.Transparent;

	public Color Outline
	{
		get;
		private set => SetProperty(ref field, value);
	} = Colors.Transparent;

	public Color Accent
	{
		get;
		private set => SetProperty(ref field, value);
	} = Colors.Transparent;

	public Color Ink
	{
		get;
		private set => SetProperty(ref field, value);
	} = Colors.Transparent;

	public void SetSwatch(IReadOnlyDictionary<string, Color> palette)
	{
		Bg = palette["Bg"];
		Raised = palette["Raised"];
		Outline = palette["Outline"];
		Accent = palette["Accent"];
		Ink = palette["Ink"];
	}
}
