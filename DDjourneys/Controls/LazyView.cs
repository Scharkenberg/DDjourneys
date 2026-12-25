using DDjourneys.Support;

namespace DDjourneys.Controls;

/// <summary>
/// A part of a page that is built only when it is first shown: <see cref="Template"/> is instantiated the first time
/// <see cref="IsShown"/> is true (it inherits the binding context), and kept afterwards. A hidden subtree in plain XAML
/// is still inflated, styled and bound with its page or card; this one costs nothing until it opens. What opens while
/// its page is on screen fades in (<see cref="Motion.RevealAsync"/>: the central animation switch decides).
/// </summary>
[ContentProperty(nameof(Template))]
public sealed class LazyView : ContentView
{
	public static readonly BindableProperty TemplateProperty = BindableProperty.Create(nameof(Template),
		typeof(DataTemplate), typeof(LazyView), null, propertyChanged: (bindable, _, _) => ((LazyView)bindable).Apply());

	public static readonly BindableProperty IsShownProperty = BindableProperty.Create(nameof(IsShown),
		typeof(bool), typeof(LazyView), false, propertyChanged: (bindable, _, _) => ((LazyView)bindable).Apply());

	public LazyView() => IsVisible = false;

	public DataTemplate? Template
	{
		get => (DataTemplate?)GetValue(TemplateProperty);
		set => SetValue(TemplateProperty, value);
	}

	public bool IsShown { get => (bool)GetValue(IsShownProperty); set => SetValue(IsShownProperty, value); }

	private void Apply()
	{
		if (IsShown && Content is null && Template?.CreateContent() is View built)
		{
			Content = built;
		}

		if (IsVisible == IsShown) return;

		IsVisible = IsShown;

		if (IsShown && Handler is not null) _ = Motion.RevealAsync(this);
	}
}
