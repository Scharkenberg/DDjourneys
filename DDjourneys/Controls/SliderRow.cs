using DDjourneys.Support;

namespace DDjourneys.Controls;

/// <summary>
/// One slider row of a settings card: the title, the current value in words (<see cref="Description"/>) and the
/// slider, whose screen-reader name is the title. Set <see cref="Maximum"/> and <see cref="Minimum"/> before
/// <see cref="Value"/> arrives (constants in XAML); <see cref="Value"/> binds two-way.
/// </summary>
public sealed partial class SliderRow : ContentView
{
	public static readonly BindableProperty TitleProperty = BindableProperty.Create(nameof(Title), typeof(string),
		typeof(SliderRow), string.Empty, propertyChanged: (row, _, value) => ((SliderRow)row).ShowTitle((string?)value));

	public static readonly BindableProperty DescriptionProperty = BindableProperty.Create(nameof(Description),
		typeof(string), typeof(SliderRow), null, propertyChanged: (row, _, value) => ((SliderRow)row)._description.Text = (string?)value);

	public static readonly BindableProperty MinimumProperty = BindableProperty.Create(nameof(Minimum), typeof(double),
		typeof(SliderRow), 0d, propertyChanged: (row, _, value) => ((SliderRow)row)._slider.Minimum = (double)value);

	public static readonly BindableProperty MaximumProperty = BindableProperty.Create(nameof(Maximum), typeof(double),
		typeof(SliderRow), 1d, propertyChanged: (row, _, value) => ((SliderRow)row)._slider.Maximum = (double)value);

	public static readonly BindableProperty ValueProperty = BindableProperty.Create(nameof(Value), typeof(double),
		typeof(SliderRow), 0d, BindingMode.TwoWay, propertyChanged: (row, _, value) => ((SliderRow)row)._slider.Value = (double)value);

	/// <summary>The slider's screen-reader hint (what the value does).</summary>
	public static readonly BindableProperty HintProperty = BindableProperty.Create(nameof(Hint), typeof(string),
		typeof(SliderRow), null, propertyChanged: (row, _, value) => SemanticProperties.SetHint(((SliderRow)row)._slider, (string?)value));

	private readonly Label _title = new();
	private readonly Label _description = new() { StyleClass = ["Caption"] };
	private readonly Slider _slider = new();

	public SliderRow()
	{
		_title.SetDynamicResource(Label.FontFamilyProperty, "FontSemibold");
		_slider.ValueChanged += (_, e) => Value = e.NewValue;

		VerticalStackLayout row = new() { Spacing = 4, Children = { _title, _description, _slider } };
		Dense.SetPadding(row, new Thickness(12, 8)); // the rows of every settings card
		Content = row;
	}

	public string Title { get => (string)GetValue(TitleProperty); set => SetValue(TitleProperty, value); }

	public string? Description { get => (string?)GetValue(DescriptionProperty); set => SetValue(DescriptionProperty, value); }

	public double Minimum { get => (double)GetValue(MinimumProperty); set => SetValue(MinimumProperty, value); }

	public double Maximum { get => (double)GetValue(MaximumProperty); set => SetValue(MaximumProperty, value); }

	public double Value { get => (double)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }

	public string? Hint { get => (string?)GetValue(HintProperty); set => SetValue(HintProperty, value); }

	private void ShowTitle(string? title)
	{
		_title.Text = title;
		SemanticProperties.SetDescription(_slider, title);
	}
}
