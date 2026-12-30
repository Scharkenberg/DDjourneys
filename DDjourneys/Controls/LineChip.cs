using System.ComponentModel;
using DDjourneys.Support;
using Microsoft.Maui.Controls.Shapes;

namespace DDjourneys.Controls;

/// <summary>
/// A line pill: a <c>Chip</c> border in the mode's look (<see cref="ChipLook"/>) around the line name. Two bindings
/// (<see cref="Look"/>, <see cref="Text"/>) instead of one per colour and shape: lists carry one chip per row.
/// A theme-aware look (walk, bike, the marked ride) is followed while the chip is loaded.
/// </summary>
public sealed partial class LineChip : Border
{
	public static readonly BindableProperty LookProperty = BindableProperty.Create(nameof(Look), typeof(ChipLook),
		typeof(LineChip), null, propertyChanged: (chip, old, _) => ((LineChip)chip).OnLookChanged((ChipLook?)old));

	public static readonly BindableProperty TextProperty = BindableProperty.Create(nameof(Text), typeof(string),
		typeof(LineChip), string.Empty, propertyChanged: (chip, _, _) => ((LineChip)chip).ShowText());

	/// <summary>A walk chip leads with the walk icon (the journey card's legs).</summary>
	public static readonly BindableProperty IsWalkProperty = BindableProperty.Create(nameof(IsWalk), typeof(bool),
		typeof(LineChip), false, propertyChanged: (chip, _, _) => ((LineChip)chip).Build());

	/// <summary>Body text and a row-sized icon instead of caption text (the simple card's first step).</summary>
	public static readonly BindableProperty IsLargeProperty = BindableProperty.Create(nameof(IsLarge), typeof(bool),
		typeof(LineChip), false, propertyChanged: (chip, _, _) => ((LineChip)chip).Build());

	private Label _label = NewLabel(false);
	private Icon? _icon;

	public LineChip()
	{
		StyleClass = ["Chip"];
		Content = _label;
		Loaded += (_, _) =>
		{
			// The theme may have changed while the chip was off screen (a page behind another one).
			if (Look is { FollowsTheme: true } look) Paint(look);
			Follow(Look, true);
		};
		Unloaded += (_, _) => Follow(Look, false);
	}

	public ChipLook? Look { get => (ChipLook?)GetValue(LookProperty); set => SetValue(LookProperty, value); }

	public string Text { get => (string)GetValue(TextProperty); set => SetValue(TextProperty, value); }

	public bool IsWalk { get => (bool)GetValue(IsWalkProperty); set => SetValue(IsWalkProperty, value); }

	public bool IsLarge { get => (bool)GetValue(IsLargeProperty); set => SetValue(IsLargeProperty, value); }

	private static Label NewLabel(bool large)
	{
		Label label = new() { LineBreakMode = LineBreakMode.TailTruncation };
		label.StyleClass = ["ChipLabel"];
		label.SetDynamicResource(Label.FontFamilyProperty, "FontSemibold");
		label.SetDynamicResource(Label.FontSizeProperty, large ? "FontBody" : "FontCaption");
		return label;
	}

	// A fresh label in a fresh row: a view that may already have native views is never moved to another parent.
	private void Build()
	{
		_label = NewLabel(IsLarge);
		ShowText();
		if (IsWalk) Motion.SetPulse(_label, true);

		_icon = IsWalk ? new Icon { Glyph = IconGlyph.Walk, Size = IsLarge ? 20 : 16, VerticalOptions = LayoutOptions.Center } : null;
		Content = _icon is null
			? _label
			: new HorizontalStackLayout { HorizontalOptions = LayoutOptions.Center, Spacing = 4, Children = { _icon, _label } };

		// Never higher than wide: the height grows with the text.
		if (IsLarge) Dense.SetMinWidth(this, 36);

		if (Look is { } look) Paint(look);
	}

	// An empty text leaves the walk icon alone (a change without footpath minutes).
	private void ShowText()
	{
		_label.Text = Text;
		_label.IsVisible = !string.IsNullOrEmpty(Text);
	}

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
		_icon?.Color = look.Text;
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
