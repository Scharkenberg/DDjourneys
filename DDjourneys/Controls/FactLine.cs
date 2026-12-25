using DDjourneys.Support;

namespace DDjourneys.Controls;

/// <summary>
/// One fact about a change or a walk in caption size, muted; <see cref="IsTight"/> turns it to the warning colour and
/// <see cref="IsWarned"/> puts the warning icon in front. Hidden while its text is empty; a long text wraps beside the icon.
/// </summary>
public sealed partial class FactLine : Grid
{
	public static readonly BindableProperty TextProperty = BindableProperty.Create(nameof(Text), typeof(string),
		typeof(FactLine), null, propertyChanged: (line, _, value) => ((FactLine)line).Say((string?)value));

	public static readonly BindableProperty IsTightProperty = BindableProperty.Create(nameof(IsTight), typeof(bool),
		typeof(FactLine), false, propertyChanged: (line, _, value) => Themed.SetIsOn(((FactLine)line)._label, (bool)value));

	public static readonly BindableProperty IsWarnedProperty = BindableProperty.Create(nameof(IsWarned), typeof(bool),
		typeof(FactLine), false, propertyChanged: (line, _, value) => ((FactLine)line).Warn((bool)value));

	private readonly Label _label = new() { LineBreakMode = LineBreakMode.WordWrap, VerticalOptions = LayoutOptions.Center };
	private Icon? _icon;

	public FactLine()
	{
		IsVisible = false;
		ColumnDefinitions = [new(GridLength.Auto), new(GridLength.Star)];
		Themed.SetText(_label, "InkMuted");
		Themed.SetOnText(_label, "Delay");
		Motion.SetPulse(_label, true);
		_label.SetDynamicResource(Label.FontFamilyProperty, "FontSemibold");
		_label.SetDynamicResource(Label.FontSizeProperty, "FontCaption");
		this.Add(_label, 1);
	}

	public string? Text { get => (string?)GetValue(TextProperty); set => SetValue(TextProperty, value); }

	public bool IsTight { get => (bool)GetValue(IsTightProperty); set => SetValue(IsTightProperty, value); }

	public bool IsWarned { get => (bool)GetValue(IsWarnedProperty); set => SetValue(IsWarnedProperty, value); }

	private void Say(string? text)
	{
		_label.Text = text;
		IsVisible = !string.IsNullOrEmpty(text);
	}

	private void Warn(bool warned)
	{
		if (_icon is null)
		{
			if (!warned) return;

			_icon = new() { Glyph = IconGlyph.Warning, Margin = new Thickness(0, 0, 6, 0), Size = 16, VerticalOptions = LayoutOptions.Start };
			_icon.SetDynamicResource(Icon.ColorProperty, "Delay");
			Add(_icon);
		}

		_icon.IsVisible = warned;
	}
}
