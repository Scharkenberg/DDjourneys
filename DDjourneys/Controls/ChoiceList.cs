using DDjourneys.Support;

namespace DDjourneys.Controls;

/// <summary>The options of one <see cref="ChoiceGroup"/> as rows (<see cref="CheckRow"/>), inside a card.</summary>
public sealed partial class ChoiceList : VerticalStackLayout
{
	public static readonly BindableProperty ChoicesProperty = BindableProperty.Create(nameof(Choices), typeof(ChoiceGroup),
		typeof(ChoiceList), null, propertyChanged: (list, _, value) => ((ChoiceList)list).Build((ChoiceGroup?)value));

	public ChoiceGroup? Choices { get => (ChoiceGroup?)GetValue(ChoicesProperty); set => SetValue(ChoicesProperty, value); }

	private void Build(ChoiceGroup? choices)
	{
		Clear();

		foreach (ChoiceOption option in choices?.Options ?? [])
		{
			CheckRow row = new() { Command = option.SelectCommand };
			row.SetBinding(SettingRow.TitleProperty, static (ChoiceOption o) => o.Title, source: option);
			row.SetBinding(CheckRow.IsSelectedProperty, static (ChoiceOption o) => o.IsSelected, source: option);
			Add(row);
		}
	}
}

/// <summary>A single-choice setting: its heading and a card with one row per option.</summary>
public sealed partial class ChoiceSection : VerticalStackLayout
{
	public static readonly BindableProperty TitleProperty = BindableProperty.Create(nameof(Title), typeof(string),
		typeof(ChoiceSection), string.Empty, propertyChanged: (section, _, value) => ((ChoiceSection)section)._title.Text = (string?)value);

	public static readonly BindableProperty ChoicesProperty = BindableProperty.Create(nameof(Choices), typeof(ChoiceGroup),
		typeof(ChoiceSection), null, propertyChanged: (section, _, value) => ((ChoiceSection)section)._list.Choices = (ChoiceGroup?)value);

	private readonly Label _title = new() { StyleClass = ["Section"] };
	private readonly ChoiceList _list = [];

	public ChoiceSection()
	{
		this.SetDynamicResource(SpacingProperty, "SpaceS");
		Add(_title);
		Add(new Border { Padding = 0, StyleClass = ["Card"], Content = _list });
	}

	public string Title { get => (string)GetValue(TitleProperty); set => SetValue(TitleProperty, value); }

	public ChoiceGroup? Choices { get => (ChoiceGroup?)GetValue(ChoicesProperty); set => SetValue(ChoicesProperty, value); }
}
