using System.ComponentModel;
using DDjourneys.Support;
using Microsoft.Maui.Controls.Shapes;

namespace DDjourneys.Controls;

/// <summary>
/// A line pill: a <c>Chip</c> border in the mode's look (<see cref="ChipLook"/>) around the line name. Two bindings
/// (<see cref="Look"/>, <see cref="Text"/>) instead of one per colour and shape: lists of rows carry one per row.
/// A theme-aware look (walk, bike, the marked ride) is followed while the chip is loaded.
/// </summary>
public sealed partial class LineChip : Border
{
	public static readonly BindableProperty LookProperty = BindableProperty.Create(nameof(Look), typeof(ChipLook),
		typeof(LineChip), null, propertyChanged: (chip, old, _) => ((LineChip)chip).OnLookChanged((ChipLook?)old));

	public static readonly BindableProperty TextProperty = BindableProperty.Create(nameof(Text), typeof(string),
		typeof(LineChip), string.Empty, propertyChanged: (chip, _, value) => ((LineChip)chip)._label.Text = (string?)value);

	private readonly Label _label = new() { LineBreakMode = LineBreakMode.TailTruncation, MaximumWidthRequest = 180 };

	public LineChip()
	{
		StyleClass = ["Chip"];
		_label.StyleClass = ["ChipLabel"];
		_label.SetDynamicResource(Label.FontFamilyProperty, "FontSemibold");
		_label.SetDynamicResource(Label.FontSizeProperty, "FontCaption");
		Content = _label;
		Loaded += (_, _) => Follow(Look, true);
		Unloaded += (_, _) => Follow(Look, false);
	}

	public ChipLook? Look { get => (ChipLook?)GetValue(LookProperty); set => SetValue(LookProperty, value); }

	public string Text { get => (string)GetValue(TextProperty); set => SetValue(TextProperty, value); }

	private void OnLookChanged(ChipLook? old)
	{
		Follow(old, false);

		if (Look is not { } look) return;

		BackgroundColor = look.Fill;
		StrokeThickness = look.StrokeThickness;
		StrokeShape = new RoundRectangle { CornerRadius = look.Corners };
		StrokeDashArray = look.Dashes;
		Paint(look);
		Follow(look, IsLoaded);
	}

	private void Paint(ChipLook look)
	{
		Stroke = look.Stroke;
		_label.TextColor = look.Text;
	}

	// Subscribed only while loaded: a shared look (the walk's) must not keep every chip it ever painted alive.
	private void Follow(ChipLook? look, bool on)
	{
		if (look is null || !look.FollowsTheme) return;

		look.PropertyChanged -= OnLookPropertyChanged;

		if (on)
		{
			look.PropertyChanged += OnLookPropertyChanged;
		}
	}

	private void OnLookPropertyChanged(object? sender, PropertyChangedEventArgs e)
	{
		if (sender is ChipLook look && ReferenceEquals(look, Look))
		{
			Paint(look);
		}
	}
}
