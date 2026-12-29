using DDjourneys.Support;

namespace DDjourneys.Controls;

/// <summary>A place the widget set-up asks for: what it is, the place chosen, and the accent outline while it is being chosen (<see cref="Themed"/>).</summary>
public sealed partial class PlaceField : Border
{
	private readonly Icon _icon = new() { Size = 22, VerticalOptions = LayoutOptions.Center };
	private readonly Label _caption = new() { StyleClass = ["Faint"] };
	private readonly Label _value = new() { LineBreakMode = LineBreakMode.TailTruncation, MaxLines = 1 };

	public PlaceField()
	{
		Icon edit = new() { Glyph = IconGlyph.Edit, Size = 20, VerticalOptions = LayoutOptions.Center };

		_icon.SetDynamicResource(Icon.ColorProperty, "Accent");
		edit.SetDynamicResource(Icon.ColorProperty, "InkMuted");
		_value.SetDynamicResource(Label.FontFamilyProperty, "FontSemibold");

		Grid row = new() { ColumnDefinitions = [new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto)], ColumnSpacing = 12 };
		row.Add(_icon);
		row.Add(new VerticalStackLayout { VerticalOptions = LayoutOptions.Center, Children = { _caption, _value } }, 1);
		row.Add(edit, 2);
		Content = row;

		Padding = new Thickness(12, 8);
		StrokeThickness = 1;
		StrokeShape = Corners.ChipShape;
		SetDynamicResource(BackgroundColorProperty, "Raised");
		Themed.SetStroke(this, "OutlineBrush");
		Themed.SetOnStroke(this, "AccentBrush");
		Dense.SetMinHeight(this, 52);
		Motion.SetFeedback(this, true);

		TapGestureRecognizer tap = new();
		tap.Tapped += (_, _) => Clicked?.Invoke(this, EventArgs.Empty);
		GestureRecognizers.Add(tap);
	}

	public IconGlyph Glyph { get => _icon.Glyph; set => _icon.Glyph = value; }

	public event EventHandler? Clicked;

	public void Show(string caption, string value, bool isEmpty)
	{
		_caption.Text = caption;
		_value.Text = value;
		_value.SetDynamicResource(Label.TextColorProperty, isEmpty ? "InkMuted" : "Ink");
	}
}
