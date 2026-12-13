using System.Windows.Input;
using DDjourneys.Localization;
using DDjourneys.Support;

namespace DDjourneys.Controls;

/// <summary>
/// The one look of a page's state line (empty, note, failure): icon + one centred line, and on a failure a
/// "Try again" button when the page names its <see cref="RetryCommand"/>. Hidden while <see cref="Text"/> is empty,
/// so pages bind only the text. Loading stays the page's own (skeleton or the pull-to-refresh spinner).
/// </summary>
public sealed partial class StatusBlock : ContentView
{
	public static readonly BindableProperty TextProperty =
		BindableProperty.Create(nameof(Text), typeof(string), typeof(StatusBlock), string.Empty,
			propertyChanged: (b, _, _) => ((StatusBlock)b).Apply());

	public static readonly BindableProperty IsErrorProperty =
		BindableProperty.Create(nameof(IsError), typeof(bool), typeof(StatusBlock), false,
			propertyChanged: (b, _, _) => ((StatusBlock)b).Apply());

	public static readonly BindableProperty RetryCommandProperty =
		BindableProperty.Create(nameof(RetryCommand), typeof(ICommand), typeof(StatusBlock), null,
			propertyChanged: (b, _, _) => ((StatusBlock)b).Apply());

	private readonly Icon _icon = new() { Size = 16, VerticalOptions = LayoutOptions.Center };

	private readonly Label _label =
		new() { StyleClass = ["Caption"], LineBreakMode = LineBreakMode.WordWrap, VerticalOptions = LayoutOptions.Center };

	private readonly Button _retry = new() { StyleClass = ["Tonal"], HorizontalOptions = LayoutOptions.Center };

	public StatusBlock()
	{
		var line =
			new Grid
			{
				ColumnDefinitions = [new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Auto)],
				ColumnSpacing = 6,
				HorizontalOptions = LayoutOptions.Center
			};

		line.Add(_icon, 0);
		line.Add(_label, 1);

		_retry.SetBinding(Button.TextProperty, new Binding("CurrentStrings.Common.TryAgain", source: LocalizationService.Current));
		Dense.SetMinHeight(_retry, 36);

		Content = new VerticalStackLayout { Spacing = 8, Padding = new Thickness(0, 8), Children = { line, _retry } };
		Apply();
	}

	public string Text
	{
		get => (string)GetValue(TextProperty);
		set => SetValue(TextProperty, value);
	}

	/// <summary>The text says something failed: warning icon in the delay colour, and the retry button.</summary>
	public bool IsError
	{
		get => (bool)GetValue(IsErrorProperty);
		set => SetValue(IsErrorProperty, value);
	}

	public ICommand? RetryCommand
	{
		get => (ICommand?)GetValue(RetryCommandProperty);
		set => SetValue(RetryCommandProperty, value);
	}

	private void Apply()
	{
		IsVisible = !string.IsNullOrWhiteSpace(Text);
		_label.Text = Text;
		_icon.Glyph = IsError ? IconGlyph.Warning : IconGlyph.Info;
		_icon.SetDynamicResource(Icon.ColorProperty, IsError ? "Delay" : "InkMuted");
		_retry.Command = RetryCommand;
		_retry.IsVisible = IsError && RetryCommand is not null;
	}
}
