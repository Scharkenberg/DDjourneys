using System.Windows.Input;
using DDjourneys.Core.Diagnostics;
using DDjourneys.Support;

namespace DDjourneys.Controls;

/// <summary>
/// One row of a list of options or details: icon, title, a line that says what is behind it and a chevron.
/// Rows that lead somewhere show a right chevron; rows that unfold in place (<see cref="IsExpandable"/>) show a
/// chevron that points down when closed and up when open, so it is always clear what a tap does.
/// </summary>
public sealed partial class SectionRow : Grid
{
	public static readonly BindableProperty GlyphProperty =
		BindableProperty.Create(nameof(Glyph), typeof(IconGlyph), typeof(SectionRow), IconGlyph.None,
			propertyChanged: (row, _, _) => ((SectionRow)row).ApplyGlyph());

	public static readonly BindableProperty TitleProperty =
		BindableProperty.Create(nameof(Title), typeof(string), typeof(SectionRow), string.Empty,
			propertyChanged: (row, _, value) => ((SectionRow)row)._title.Text = (string?)value);

	public static readonly BindableProperty SummaryProperty =
		BindableProperty.Create(nameof(Summary), typeof(string), typeof(SectionRow), string.Empty,
			propertyChanged: (row, _, value) => ((SectionRow)row).Say((string?)value));

	public static readonly BindableProperty IsExpandableProperty =
		BindableProperty.Create(nameof(IsExpandable), typeof(bool), typeof(SectionRow), false,
			propertyChanged: (row, _, _) => ((SectionRow)row).RefreshChevron());

	public static readonly BindableProperty IsExpandedProperty =
		BindableProperty.Create(nameof(IsExpanded), typeof(bool), typeof(SectionRow), false,
			propertyChanged: (row, _, _) => ((SectionRow)row).RefreshChevron());

	public static readonly BindableProperty CommandProperty =
		BindableProperty.Create(nameof(Command), typeof(ICommand), typeof(SectionRow), null);

	private readonly Icon _icon = new() { Size = 22, VerticalOptions = LayoutOptions.Center };
	private readonly Icon _chevron = new() { Size = 20, VerticalOptions = LayoutOptions.Center };
	private readonly Label _title = new() { LineBreakMode = LineBreakMode.TailTruncation };
	private readonly VerticalStackLayout _text = new() { Spacing = 1, VerticalOptions = LayoutOptions.Center };
	private Label? _summary;

	public SectionRow()
	{
		_icon.SetDynamicResource(Icon.ColorProperty, "Accent");
		_chevron.SetDynamicResource(Icon.ColorProperty, "InkMuted");
		_title.SetDynamicResource(Label.FontFamilyProperty, "FontSemibold");

		_text.Add(_title);

		ColumnSpacing = 12;
		ColumnDefinitions = [new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto)];
		Add(_icon);
		this.Add(_text, 1);
		this.Add(_chevron, 2);

		Dense.SetPadding(this, new Thickness(12, 8)); // the rows of every settings card
		Dense.SetMinHeight(this, 52);

		var tap = new TapGestureRecognizer();
		tap.Tapped += (_, _) =>
		{
			Tapped?.Invoke(this, EventArgs.Empty);

			if (Route is { } route) _ = OpenAsync(route);

			if (Command is { } command && command.CanExecute(null))
			{
				command.Execute(null);
			}
		};

		GestureRecognizers.Add(tap);
		Motion.SetFeedback(this, true);

		ApplyGlyph();
		RefreshChevron();
	}

	/// <summary>Raised on every tap, before <see cref="Command"/> runs (code-behind pages).</summary>
	public event EventHandler? Tapped;

	public IconGlyph Glyph
	{
		get => (IconGlyph)GetValue(GlyphProperty);
		set => SetValue(GlyphProperty, value);
	}

	public string Title { get => (string)GetValue(TitleProperty); set => SetValue(TitleProperty, value); }

	public string Summary
	{
		get => (string)GetValue(SummaryProperty);
		set => SetValue(SummaryProperty, value);
	}

	/// <summary>The row unfolds something below it (chevron down/up) instead of leading to another page.</summary>
	public bool IsExpandable
	{
		get => (bool)GetValue(IsExpandableProperty);
		set => SetValue(IsExpandableProperty, value);
	}

	public bool IsExpanded
	{
		get => (bool)GetValue(IsExpandedProperty);
		set => SetValue(IsExpandedProperty, value);
	}

	public ICommand? Command
	{
		get => (ICommand?)GetValue(CommandProperty);
		set => SetValue(CommandProperty, value);
	}

	/// <summary>The page a tap opens, from the page of the row's view model (<see cref="Panes"/>): a navigation row needs no command.</summary>
	public string? Route { get; set; }

	private async Task OpenAsync(string route)
	{
		try
		{
			await Panes.GoToAsync(route, [], BindingContext);
		}
		catch (Exception ex) { DiagnosticLog.Write($"Opening '{route}' failed: {ex.Message}"); }
	}

	/// <summary>A row without a glyph starts with its text: the icon column then takes no room.</summary>
	private void ApplyGlyph()
	{
		bool hasGlyph = Glyph != IconGlyph.None;

		_icon.Glyph = Glyph;
		_icon.IsVisible = hasGlyph;

		SetColumn((IView)_text, hasGlyph ? 1 : 0);
		SetColumnSpan((IView)_text, hasGlyph ? 1 : 2);
	}

	private void Say(string? summary)
	{
		if (_summary is null)
		{
			if (string.IsNullOrEmpty(summary)) return;

			_text.Add(_summary = new() { StyleClass = ["Caption"] });
		}

		_summary.Text = summary;
		_summary.IsVisible = !string.IsNullOrEmpty(summary);
	}

	private void RefreshChevron()
	{
		_chevron.Glyph =
			IsExpandable ? IsExpanded ? IconGlyph.ChevronUp : IconGlyph.ChevronDown : IconGlyph.ChevronRight;
	}
}
