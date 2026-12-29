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
		propertyChanged: (row, _, value) =>
		{
			((SettingRow)row).ShowTitle((string?)value);
			((SettingRow)row).Said();
		});

	public static readonly BindableProperty DescriptionProperty = BindableProperty.Create(nameof(Description),
		typeof(string), typeof(SettingRow), null, propertyChanged: (row, _, value) =>
		{
			((SettingRow)row).Describe((string?)value);
			((SettingRow)row).Said();
		});

	private readonly Label _title = new();
	private readonly VerticalStackLayout _text = new() { Spacing = 1, VerticalOptions = LayoutOptions.Center };
	private Label? _description;

	protected SettingRow(View end)
	{
		_title.SetDynamicResource(Label.FontFamilyProperty, "FontSemibold");

		Row = new Grid { ColumnDefinitions = [new(GridLength.Star), new(GridLength.Auto)] };
		Row.SetDynamicResource(Grid.ColumnSpacingProperty, "SpaceM");
		_text.Add(_title);
		Row.Add(_text);
		Row.Add(end, 1);

		// The rows of every settings card.
		Dense.SetPadding(Row, new Thickness(12, 8));
		Dense.SetMinHeight(Row, 52);

		Content = Row;
	}

	/// <summary>
	/// In a bound list (a plain stack) every row but the first draws the hairline above it; a <see cref="RowCard"/>
	/// draws its own between its rows.
	/// </summary>
	protected override void OnParentSet()
	{
		base.OnParentSet();

		// Before the row has native views: it moves under its hairline.
		if (Handler is null && ReferenceEquals(Content, Row) && Parent is VerticalStackLayout { Parent: not RowCard, Count: > 0 } stack
			&& !ReferenceEquals(stack[0], this))
		{
			Content = null;
			Content = new VerticalStackLayout { Children = { new BoxView { StyleClass = ["Divider"] }, Row } };
		}
	}

	private void Describe(string? description)
	{
		if (_description is null)
		{
			if (string.IsNullOrEmpty(description)) return;

			_text.Add(_description = new() { StyleClass = ["Caption"] });
		}

		_description.Text = description;
		_description.IsVisible = !string.IsNullOrEmpty(description);
	}

	public string Title { get => (string)GetValue(TitleProperty); set => SetValue(TitleProperty, value); }

	public string? Description
	{
		get => (string?)GetValue(DescriptionProperty);
		set => SetValue(DescriptionProperty, value);
	}

	protected Grid Row { get; }

	/// <summary>Title or description changed.</summary>
	protected virtual void Said() { }

	protected virtual void ShowTitle(string? title) => _title.Text = title;
}
