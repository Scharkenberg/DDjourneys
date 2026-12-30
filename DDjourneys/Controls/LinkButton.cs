using System.Windows.Input;
using DDjourneys.Support;
using Microsoft.Maui.Layouts;

namespace DDjourneys.Controls;

/// <summary>
/// An action said in words, without a box: accent text with an accent icon in front of it (<see cref="Lead"/>) or behind
/// it (<see cref="Glyph"/>), as tall as every button. The one look of tappable text in the app.
/// </summary>
public sealed partial class LinkButton : HorizontalStackLayout
{
	public static readonly BindableProperty TextProperty = BindableProperty.Create(nameof(Text), typeof(string),
		typeof(LinkButton), string.Empty, propertyChanged: (link, _, value) => ((LinkButton)link)._label.Text = (string?)value);

	/// <summary>Set once, from XAML.</summary>
	public static readonly BindableProperty LeadProperty = BindableProperty.Create(nameof(Lead), typeof(IconGlyph),
		typeof(LinkButton), IconGlyph.None, propertyChanged: (link, _, value) => ((LinkButton)link).Insert(0, IconOf((IconGlyph)value)));

	/// <summary>Set once, from XAML, before <see cref="Turn"/>.</summary>
	public static readonly BindableProperty GlyphProperty = BindableProperty.Create(nameof(Glyph), typeof(IconGlyph),
		typeof(LinkButton), IconGlyph.None, propertyChanged: (link, _, value) => ((LinkButton)link).Trail((IconGlyph)value));

	/// <summary>How far the icon behind the text is turned: the chevron of something that unfolds.</summary>
	public static readonly BindableProperty TurnProperty = BindableProperty.Create(nameof(Turn), typeof(double), typeof(LinkButton), 0d,
		propertyChanged: (link, _, value) => { if (((LinkButton)link)._trail is { } icon) Motion.SetTurn(icon, (double)value); });

	public static readonly BindableProperty CommandProperty = BindableProperty.Create(nameof(Command), typeof(ICommand), typeof(LinkButton));

	public static readonly BindableProperty CommandParameterProperty = BindableProperty.Create(nameof(CommandParameter), typeof(object), typeof(LinkButton));

	private readonly Label _label = new() { LineBreakMode = LineBreakMode.WordWrap, MaxLines = 2, VerticalOptions = LayoutOptions.Center };
	private Icon? _trail;

	public LinkButton()
	{
		Spacing = 4;
		Dense.SetMinHeight(this, 36);
		Motion.SetFeedback(this, true);

		_label.SetDynamicResource(Label.FontFamilyProperty, "FontSemibold");
		_label.SetDynamicResource(Label.FontSizeProperty, "FontCaption");
		_label.SetDynamicResource(Label.TextColorProperty, "Accent");
		Add(_label);

		TapGestureRecognizer tap = new();
		tap.Tapped += (_, _) => { if (Command?.CanExecute(CommandParameter) == true) Command.Execute(CommandParameter); };
		GestureRecognizers.Add(tap);
	}

	public string? Text { get => (string?)GetValue(TextProperty); set => SetValue(TextProperty, value); }

	public IconGlyph Lead { get => (IconGlyph)GetValue(LeadProperty); set => SetValue(LeadProperty, value); }

	public IconGlyph Glyph { get => (IconGlyph)GetValue(GlyphProperty); set => SetValue(GlyphProperty, value); }

	public double Turn { get => (double)GetValue(TurnProperty); set => SetValue(TurnProperty, value); }

	public ICommand? Command { get => (ICommand?)GetValue(CommandProperty); set => SetValue(CommandProperty, value); }

	public object? CommandParameter { get => GetValue(CommandParameterProperty); set => SetValue(CommandParameterProperty, value); }

	protected override ILayoutManager CreateLayoutManager() => new Manager(this);

	private void Trail(IconGlyph glyph)
	{
		Add(_trail = IconOf(glyph));
		Motion.SetTurn(_trail, Turn);
	}

	private static Icon IconOf(IconGlyph glyph)
	{
		Icon icon = new() { Glyph = glyph, Size = 16, VerticalOptions = LayoutOptions.Center };
		icon.SetDynamicResource(Icon.ColorProperty, "Accent");
		return icon;
	}

	/// <summary>A row that gives its text the room there is: a stack asks for none, and large text ran out of the card.</summary>
	private sealed class Manager(LinkButton link) : HorizontalStackLayoutManager(link)
	{
		public override Size Measure(double widthConstraint, double heightConstraint)
		{
			Size size = base.Measure(double.PositiveInfinity, heightConstraint);

			if (size.Width <= widthConstraint) return size;

			IView text = link._label;
			text.Measure(Math.Max(0, widthConstraint - (size.Width - text.DesiredSize.Width)), double.PositiveInfinity);

			return new(widthConstraint, Math.Max(size.Height, text.DesiredSize.Height + link.Padding.VerticalThickness));
		}
	}
}
