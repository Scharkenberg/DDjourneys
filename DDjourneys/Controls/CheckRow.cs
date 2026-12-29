using System.Windows.Input;
using DDjourneys.Support;

namespace DDjourneys.Controls;

/// <summary>
/// One option of a single-choice settings card: the accent check shows while <see cref="IsSelected"/>; a tap runs
/// <see cref="Command"/> with <see cref="CommandParameter"/>.
/// </summary>
public sealed partial class CheckRow : SettingRow
{
	public static readonly BindableProperty IsSelectedProperty = BindableProperty.Create(nameof(IsSelected),
		typeof(bool), typeof(CheckRow), false,
		propertyChanged: (row, _, value) =>
		{
			Grid line = ((CheckRow)row).Row;
			((View)line.Children[1]).IsVisible = (bool)value;
			Chosen.SetIsOn(line, (bool)value);
		});

	public static readonly BindableProperty CommandProperty =
		BindableProperty.Create(nameof(Command), typeof(ICommand), typeof(CheckRow), null);

	public static readonly BindableProperty CommandParameterProperty =
		BindableProperty.Create(nameof(CommandParameter), typeof(object), typeof(CheckRow), null);

	public CheckRow() : base(Check())
	{
		Chosen.SetIsOn(Row, false);

		var tap = new TapGestureRecognizer();
		tap.Tapped += (_, _) =>
		{
			if (Command is { } command && command.CanExecute(CommandParameter)) command.Execute(CommandParameter);
		};
		Row.GestureRecognizers.Add(tap);
		Motion.SetFeedback(Row, true);
	}

	public bool IsSelected { get => (bool)GetValue(IsSelectedProperty); set => SetValue(IsSelectedProperty, value); }

	public ICommand? Command { get => (ICommand?)GetValue(CommandProperty); set => SetValue(CommandProperty, value); }

	public object? CommandParameter
	{
		get => GetValue(CommandParameterProperty);
		set => SetValue(CommandParameterProperty, value);
	}

	/// <summary>The row is spoken as one thing, or its mark would belong to nothing.</summary>
	protected override void Said() =>
		SemanticProperties.SetDescription(Row, string.IsNullOrEmpty(Description) ? Title : $"{Title}, {Description}");

	private static Icon Check()
	{
		var check = new Icon { Glyph = IconGlyph.Check, Size = 20, IsVisible = false };
		check.VerticalOptions = LayoutOptions.Center;
		check.SetDynamicResource(Icon.ColorProperty, "Accent");
		return check;
	}
}
