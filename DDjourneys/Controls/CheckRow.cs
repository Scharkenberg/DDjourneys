using System.Windows.Input;
using DDjourneys.Support;

namespace DDjourneys.Controls;

/// <summary>
/// One option of a single-choice settings card: the title, an optional line that says what it means (hidden while
/// empty) and the accent check while <see cref="IsSelected"/>. A tap runs <see cref="Command"/> with
/// <see cref="CommandParameter"/>.
/// </summary>
public sealed partial class CheckRow : ContentView
{
	public static readonly BindableProperty TitleProperty = BindableProperty.Create(nameof(Title), typeof(string),
		typeof(CheckRow), string.Empty, propertyChanged: (row, _, value) => ((CheckRow)row)._title.Text = (string?)value);

	public static readonly BindableProperty DescriptionProperty = BindableProperty.Create(nameof(Description),
		typeof(string), typeof(CheckRow), null, propertyChanged: (row, _, value) =>
		{
			Label description = ((CheckRow)row)._description;
			description.Text = (string?)value;
			description.IsVisible = !string.IsNullOrEmpty((string?)value);
		});

	public static readonly BindableProperty IsSelectedProperty = BindableProperty.Create(nameof(IsSelected),
		typeof(bool), typeof(CheckRow), false,
		propertyChanged: (row, _, value) => ((CheckRow)row)._check.IsVisible = (bool)value);

	public static readonly BindableProperty CommandProperty =
		BindableProperty.Create(nameof(Command), typeof(ICommand), typeof(CheckRow), null);

	public static readonly BindableProperty CommandParameterProperty =
		BindableProperty.Create(nameof(CommandParameter), typeof(object), typeof(CheckRow), null);

	private readonly Label _title = new();
	private readonly Label _description = new() { IsVisible = false, StyleClass = ["Caption"] };
	private readonly Icon _check =
		new() { Glyph = IconGlyph.Check, Size = 20, IsVisible = false, VerticalOptions = LayoutOptions.Center };

	public CheckRow()
	{
		_title.SetDynamicResource(Label.FontFamilyProperty, "FontSemibold");
		_check.SetDynamicResource(Icon.ColorProperty, "Accent");

		var grid = new Grid { ColumnDefinitions = [new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto)] };
		grid.SetDynamicResource(Grid.ColumnSpacingProperty, "SpaceM");
		grid.Add(new VerticalStackLayout { Spacing = 1, VerticalOptions = LayoutOptions.Center, Children = { _title, _description } });
		grid.Add(_check, 1);

		var tap = new TapGestureRecognizer();
		tap.Tapped += (_, _) =>
		{
			if (Command is { } command && command.CanExecute(CommandParameter)) command.Execute(CommandParameter);
		};
		grid.GestureRecognizers.Add(tap);
		Motion.SetFeedback(grid, true);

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

	public bool IsSelected { get => (bool)GetValue(IsSelectedProperty); set => SetValue(IsSelectedProperty, value); }

	public ICommand? Command { get => (ICommand?)GetValue(CommandProperty); set => SetValue(CommandProperty, value); }

	public object? CommandParameter
	{
		get => GetValue(CommandParameterProperty);
		set => SetValue(CommandParameterProperty, value);
	}
}
