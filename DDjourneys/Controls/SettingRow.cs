using DDjourneys.Support;

namespace DDjourneys.Controls;

/// <summary>
/// The shape of every row of a settings card: the title, an optional line that says what it means (hidden while
/// empty) and a control at the end (<see cref="SwitchRow"/>, <see cref="CheckRow"/>).
/// </summary>
public abstract partial class SettingRow : ContentView
{
	public static readonly BindableProperty TitleProperty = BindableProperty.Create(nameof(Title), typeof(string),
		typeof(SettingRow), string.Empty,
		propertyChanged: (row, _, value) => ((SettingRow)row).ShowTitle((string?)value));

	public static readonly BindableProperty DescriptionProperty = BindableProperty.Create(nameof(Description),
		typeof(string), typeof(SettingRow), null, propertyChanged: (row, _, value) =>
		{
			Label description = ((SettingRow)row)._description;
			description.Text = (string?)value;
			description.IsVisible = !string.IsNullOrEmpty((string?)value);
		});

	private readonly Label _title = new();
	private readonly Label _description = new() { IsVisible = false, StyleClass = ["Caption"] };

	protected SettingRow(View end)
	{
		_title.SetDynamicResource(Label.FontFamilyProperty, "FontSemibold");

		Row = new Grid { ColumnDefinitions = [new(GridLength.Star), new(GridLength.Auto)] };
		Row.SetDynamicResource(Grid.ColumnSpacingProperty, "SpaceM");
		Row.Add(
			new VerticalStackLayout { Spacing = 1, VerticalOptions = LayoutOptions.Center, Children = { _title, _description } });
		Row.Add(end, 1);

		// The rows of every settings card.
		Dense.SetPadding(Row, new Thickness(12, 8));
		Dense.SetMinHeight(Row, 52);

		Content = Row;
	}

	public string Title { get => (string)GetValue(TitleProperty); set => SetValue(TitleProperty, value); }

	public string? Description
	{
		get => (string?)GetValue(DescriptionProperty);
		set => SetValue(DescriptionProperty, value);
	}

	protected Grid Row { get; }

	protected virtual void ShowTitle(string? title) => _title.Text = title;
}
