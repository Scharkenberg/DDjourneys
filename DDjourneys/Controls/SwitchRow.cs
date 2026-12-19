using DDjourneys.Support;

namespace DDjourneys.Controls;

/// <summary>
/// One switch row of a settings card: the title, an optional line that says what the switch does (hidden while empty)
/// and the switch, whose screen-reader name is the title. <see cref="IsToggled"/> binds two-way; a value the source
/// refuses and notifies back moves the switch back.
/// </summary>
public sealed partial class SwitchRow : ContentView
{
	public static readonly BindableProperty TitleProperty = BindableProperty.Create(nameof(Title), typeof(string),
		typeof(SwitchRow), string.Empty, propertyChanged: (row, _, value) => ((SwitchRow)row).ShowTitle((string?)value));

	public static readonly BindableProperty DescriptionProperty = BindableProperty.Create(nameof(Description),
		typeof(string), typeof(SwitchRow), null, propertyChanged: (row, _, value) =>
		{
			Label description = ((SwitchRow)row)._description;
			description.Text = (string?)value;
			description.IsVisible = !string.IsNullOrEmpty((string?)value);
		});

	public static readonly BindableProperty IsToggledProperty = BindableProperty.Create(nameof(IsToggled),
		typeof(bool), typeof(SwitchRow), false, BindingMode.TwoWay,
		propertyChanged: (row, _, value) => ((SwitchRow)row)._switch.IsToggled = (bool)value);

	private readonly Label _title = new();
	private readonly Label _description = new() { IsVisible = false, StyleClass = ["Caption"] };
	private readonly Switch _switch = new() { VerticalOptions = LayoutOptions.Center };

	public SwitchRow()
	{
		_title.SetDynamicResource(Label.FontFamilyProperty, "FontSemibold");
		_switch.Toggled += (_, e) => IsToggled = e.Value;

		var grid = new Grid { ColumnDefinitions = [new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto)] };
		grid.SetDynamicResource(Grid.ColumnSpacingProperty, "SpaceM");
		grid.Add(new VerticalStackLayout { Spacing = 1, VerticalOptions = LayoutOptions.Center, Children = { _title, _description } });
		grid.Add(_switch, 1);

		// The rows of every settings card.
		Dense.SetPadding(grid, new Thickness(12, 8));
		Dense.SetMinHeight(grid, 52);

		Content = grid;
	}

	public string Title { get => (string)GetValue(TitleProperty); set => SetValue(TitleProperty, value); }

	public string? Description
	{
		get => (string?)GetValue(DescriptionProperty);
		set => SetValue(DescriptionProperty, value);
	}

	public bool IsToggled { get => (bool)GetValue(IsToggledProperty); set => SetValue(IsToggledProperty, value); }

	private void ShowTitle(string? title)
	{
		_title.Text = title;
		SemanticProperties.SetDescription(_switch, title);
	}
}
