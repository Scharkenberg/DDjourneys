using System.Windows.Input;
using DDjourneys.Support;

namespace DDjourneys.Controls;

/// <summary>
/// A tappable chip (the <c>ChipButton</c> style: one height, square corners): an optional icon and one line of
/// semibold text. A toggle sets <see cref="IsOn"/>: off wears the tonal look (accent-soft fill, accent text),
/// on the filled one (accent fill, on-accent text) - the departures/arrivals pair; every chip that can be on.
/// </summary>
public sealed partial class ChipButton : Border
{
	public static readonly BindableProperty TextProperty = BindableProperty.Create(nameof(Text), typeof(string),
		typeof(ChipButton), string.Empty, propertyChanged: (chip, _, value) => ((ChipButton)chip).Say((string?)value));

	/// <summary>An accent icon in front of the text (set once, from XAML).</summary>
	public static readonly BindableProperty GlyphProperty = BindableProperty.Create(nameof(Glyph), typeof(IconGlyph),
		typeof(ChipButton), IconGlyph.None, propertyChanged: (chip, _, value) => ((ChipButton)chip).Lead((IconGlyph)value));

	public static readonly BindableProperty CommandProperty =
		BindableProperty.Create(nameof(Command), typeof(ICommand), typeof(ChipButton));

	public static readonly BindableProperty CommandParameterProperty =
		BindableProperty.Create(nameof(CommandParameter), typeof(object), typeof(ChipButton));

	/// <summary>Null: an action chip. True/false: a toggle in its on or off look.</summary>
	public static readonly BindableProperty IsOnProperty = BindableProperty.Create(nameof(IsOn), typeof(bool?),
		typeof(ChipButton), null, propertyChanged: (chip, _, value) => ((ChipButton)chip).Toggle((bool?)value));

	private Icon? _icon;

	private readonly Label _label = new() { LineBreakMode = LineBreakMode.NoWrap, HorizontalOptions = LayoutOptions.Center, VerticalOptions = LayoutOptions.Center };

	public ChipButton()
	{
		StyleClass = ["ChipButton"];
		_label.SetDynamicResource(Label.FontFamilyProperty, "FontSemibold");
		Content = _label;
		Motion.SetFeedback(this, true);
#if ANDROID
		// MAUI's NoWrap only limits the lines: a label a fraction of a pixel too narrow still broke at the space ("30 min" read "30").
		_label.HandlerChanged += (_, _) => (_label.Handler?.PlatformView as global::Android.Widget.TextView)?.SetHorizontallyScrolling(true);
#endif

		TapGestureRecognizer tap = new();
		tap.Tapped += (_, _) => { if (Command?.CanExecute(CommandParameter) == true) Command.Execute(CommandParameter); };
		GestureRecognizers.Add(tap);
	}

	public string Text { get => (string)GetValue(TextProperty); set => SetValue(TextProperty, value); }

	public IconGlyph Glyph { get => (IconGlyph)GetValue(GlyphProperty); set => SetValue(GlyphProperty, value); }

	public ICommand? Command { get => (ICommand?)GetValue(CommandProperty); set => SetValue(CommandProperty, value); }

	public object? CommandParameter { get => GetValue(CommandParameterProperty); set => SetValue(CommandParameterProperty, value); }

	public bool? IsOn { get => (bool?)GetValue(IsOnProperty); set => SetValue(IsOnProperty, value); }

	/// <summary>Without a text the icon stands alone, in the middle.</summary>
	private void Say(string? text)
	{
		_label.Text = text;
		_label.IsVisible = !string.IsNullOrEmpty(text);
	}

	private void Toggle(bool? on)
	{
		if (on is not { } value) return;

		Themed.SetBackground(this, "AccentSoft");
		Themed.SetOnBackground(this, "Accent");
		Themed.SetText(_label, "Accent");
		Themed.SetOnText(_label, "OnAccent");
		Themed.SetIsOn(this, value);
		Themed.SetIsOn(_label, value);
		_icon?.SetDynamicResource(Icon.ColorProperty, value ? "OnAccent" : "Accent");
	}

	// Built before the handler exists (XAML sets it first): no view with native views changes parent.
	private void Lead(IconGlyph glyph)
	{
		if (glyph == IconGlyph.None || Content != _label) return;

		_label.IsVisible = Text.Length > 0;

		_icon = new() { Glyph = glyph, Size = 16, VerticalOptions = LayoutOptions.Center };
		_icon.SetDynamicResource(Icon.ColorProperty, IsOn == true ? "OnAccent" : "Accent");

		// The label leaves the border first: taken out afterwards it lost its new parent, and with it every later theme and text size.
		Content = null;
		Content = new HorizontalStackLayout { Spacing = 6, Children = { _icon, _label } };
	}
}
