using DDjourneys.Core.Diagnostics;
using DDjourneys.Localization;
using DDjourneys.Support;
using Microsoft.Maui.Controls.Shapes;

namespace DDjourneys.Controls;

/// <summary>
/// Displays provider notices richly: severity accent bar and glyph, paragraphs, hanging bullets, tappable links,
/// and a fold for notices that have more to show than one line. Several notices of one place (<see cref="Texts"/>)
/// share ONE card, one row each, divided by hairlines.
/// </summary>
public sealed partial class NoticeCard : ContentView
{
	private readonly LocalizationService _localization =
		LocalizationService.Current;

	public static readonly BindableProperty TextProperty =
		BindableProperty.Create(
			nameof(Text),
			typeof(string),
			typeof(NoticeCard),
			string.Empty);

	public static readonly BindableProperty ExpandedProperty =
		BindableProperty.Create(
			nameof(Expanded),
			typeof(bool),
			typeof(NoticeCard),
			false);

	public static readonly BindableProperty TechnicalProperty =
		BindableProperty.Create(
			nameof(Technical),
			typeof(bool),
			typeof(NoticeCard),
			false);

	public static readonly BindableProperty TextsProperty =
		BindableProperty.Create(
			nameof(Texts),
			typeof(IReadOnlyList<string>),
			typeof(NoticeCard));

	/// <summary>A notice shorter than this, in one paragraph without links, is shown whole: it has nothing to fold.</summary>
	private const int FoldableLength = 80;

	/// <summary>The passenger flipped the card away from its start state ("Expand notices").</summary>
	private bool _toggled;

	/// <summary>Several notices shown in one card (wins over <see cref="Text"/> when set).</summary>
	public IReadOnlyList<string>? Texts
	{
		get => (IReadOnlyList<string>?)GetValue(TextsProperty);
		set => SetValue(TextsProperty, value);
	}

	public string Text
	{
		get => (string)GetValue(TextProperty);
		set => SetValue(TextProperty, value);
	}

	/// <summary>Start unfolded.</summary>
	public bool Expanded
	{
		get => (bool)GetValue(ExpandedProperty);
		set => SetValue(ExpandedProperty, value);
	}

	/// <summary>Show full URLs next to link labels.</summary>
	public bool Technical
	{
		get => (bool)GetValue(TechnicalProperty);
		set => SetValue(TechnicalProperty, value);
	}

	protected override void OnHandlerChanged()
	{
		// Detach first so a handler swap never subscribes twice.
		_localization.PropertyChanged -= OnLocalizationChanged;

		if (Handler is not null)
		{
			_localization.PropertyChanged += OnLocalizationChanged;
		}

		base.OnHandlerChanged();
	}

	protected override void OnPropertyChanged(string? propertyName = null)
	{
		base.OnPropertyChanged(propertyName);

		if (propertyName is nameof(Text)
			or nameof(Texts)
			or nameof(Expanded)
			or nameof(Technical))
		{
			if (propertyName is not nameof(Technical))
			{
				_toggled = false;
			}

			Rebuild();
		}
	}

	private void OnLocalizationChanged(
		object? sender,
		System.ComponentModel.PropertyChangedEventArgs e)
	{
		MainThread.BeginInvokeOnMainThread(() => Rebuild(force: true));
	}

	/// <summary>What the card was last built from: the bindings of one row arrive one by one, most change nothing.</summary>
	private (IReadOnlyList<string>? Texts, string? Text, bool Expanded, bool Technical) _built;

	private void Rebuild(bool force = false)
	{
		// Texts wins over Text, so Text only counts without them.
		var state = (Texts, Texts is { Count: > 0 } ? null : Text, Expanded, Technical);

		if (!force && _built == state)
		{
			return;
		}

		_built = state;

		try
		{
			Content = Build();
		}
		catch (Exception ex)
		{
			DiagnosticLog.Write(
				$"NoticeCard fallback: {ex}");

			Content = new Label
			{
				Text = Text ?? string.Empty,
				LineBreakMode = LineBreakMode.WordWrap
			};
		}
	}

	private Border? Build()
	{
		IReadOnlyList<string> texts =
			Texts is { Count: > 0 } many
				? many
				: string.IsNullOrWhiteSpace(Text) ? (string[])[] : (string[])[Text];

		JourneyStrings strings = _localization.CurrentStrings.Journey;

		var items = new List<(IReadOnlyList<NoticeBlock> Blocks, bool Warning)>();

		foreach (string text in texts)
		{
			IReadOnlyList<NoticeBlock> blocks = NoticeText.Parse(text, Technical);

			if (blocks.Count > 0)
			{
				items.Add((blocks, NoticeText.SeverityOf(text) == NoticeSeverity.Warning));
			}
		}

		if (items.Count == 0)
		{
			return null;
		}

		bool anyWarning = items.Any(item => item.Warning);

		// The CARD folds, as one: folded it is one line (the first notice, "+N" for the others) and the whole card is
		// the toggle; open it shows every notice in full and the chevron folds it again. "Expand notices" decides how
		// it starts. Only a card with nothing more to show (one short, single-paragraph notice without links) has no fold.
		bool foldable = items.Count > 1 || HasMore(items[0].Blocks);
		bool open = !foldable || (Expanded != _toggled);

		var rows = new VerticalStackLayout { Spacing = 0 };

		if (open)
		{
			for (int i = 0; i < items.Count; i++)
			{
				if (i > 0)
				{
					var divider = new BoxView { HeightRequest = 1, Margin = new Thickness(26, 0, 12, 0) };
					divider.SetDynamicResource(BoxView.ColorProperty, "Outline");
					rows.Add(divider);
				}

				var body = new VerticalStackLayout { Spacing = 4 };

				foreach (NoticeBlock block in items[i].Blocks)
				{
					body.Add(BlockView(block, -1));
				}

				rows.Add(ItemRow(items[i].Warning, body, i == 0 && foldable ? Chevron(false, strings) : null));
			}
		}
		else
		{
			var line =
				new Grid
				{
					ColumnDefinitions = [new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto)],
					ColumnSpacing = 6
				};

			line.Add(TextView((NoticeSpan[])[new NoticeSpan(NoticeText.Plain(items[0].Blocks), null)], 1), 0);

			if (items.Count > 1)
			{
				var more =
					new Label
					{
						Text = $"+{items.Count - 1}",
						VerticalOptions = LayoutOptions.Center
					};

				more.SetDynamicResource(Label.TextColorProperty, "InkMuted");
				more.SetDynamicResource(Label.FontSizeProperty, "FontCaption");
				line.Add(more, 1);
			}

			rows.Add(ItemRow(anyWarning, line, Chevron(true, strings)));
		}

		var bar = new BoxView { WidthRequest = 3 };
		bar.SetDynamicResource(BoxView.ColorProperty, anyWarning ? "Delay" : "Accent");

		var content =
			new Grid
			{
				ColumnDefinitions = [new ColumnDefinition(3), new ColumnDefinition(GridLength.Star)],
				ColumnSpacing = 8
			};

		content.Add(bar, 0);
		content.Add(rows, 1);

		var card =
			new Border
			{
				StrokeThickness = 0,
				StrokeShape = new RoundRectangle { CornerRadius = new CornerRadius(4) },
				Padding = 0,
				Content = content
			};

		card.SetDynamicResource(VisualElement.BackgroundColorProperty, "Raised");

		if (!open)
		{
			card.GestureRecognizers.Add(new TapGestureRecognizer { Command = new Command(Toggle) });
			Motion.SetFeedback(card, true);
		}

		SemanticProperties.SetDescription(
			card,
			string.Join(". ", items.Select(item => $"{(item.Warning ? strings.Warning : strings.Notice)}: {NoticeText.Plain(item.Blocks)}")));

		return card;
	}

	/// <summary>A notice with more than one line's worth: several paragraphs, a link, or a long text.</summary>
	private static bool HasMore(IReadOnlyList<NoticeBlock> blocks) =>
		blocks.Count > 1
		|| NoticeText.Plain(blocks).Length > FoldableLength
		|| blocks.Any(b => b.Spans.Any(s => s.Url is not null));

	/// <summary>Glyph, content and (on the first row of a foldable card) the fold.</summary>
	private static Grid ItemRow(bool warning, View content, View? fold)
	{
		var glyph =
			new Icon
			{
				Glyph = warning ? IconGlyph.Warning : IconGlyph.Info,
				Size = 18,
				VerticalOptions = LayoutOptions.Start,
				Margin = new Thickness(0, 9, 0, 0)
			};

		glyph.SetDynamicResource(Icon.ColorProperty, warning ? "Delay" : "Accent");

		content.Margin = new Thickness(0, 8, fold is null ? 12 : 0, 8);

		var row =
			new Grid
			{
				ColumnDefinitions =
				[
					new ColumnDefinition(GridLength.Auto),
					new ColumnDefinition(GridLength.Star),
					new ColumnDefinition(GridLength.Auto)
				],
				ColumnSpacing = 8
			};

		row.Add(glyph, 0);
		row.Add(content, 1);

		if (fold is not null)
		{
			row.Add(fold, 2);
		}

		return row;
	}

	private Grid Chevron(bool folded, JourneyStrings strings)
	{
		var chevron =
			new Icon
			{
				Glyph = folded ? IconGlyph.ChevronDown : IconGlyph.ChevronUp,
				Size = 16,
				VerticalOptions = LayoutOptions.Start,
				HorizontalOptions = LayoutOptions.Center
			};

		chevron.SetDynamicResource(Icon.ColorProperty, "InkMuted");

		var toggle =
			new Grid
			{
				WidthRequest = 36,
				MinimumHeightRequest = 32,
				Padding = new Thickness(0, 10, 0, 0),
				Children = { chevron }
			};

		SemanticProperties.SetDescription(toggle, folded ? strings.ShowFullNotice : strings.ShowLessNotice);
		// Folded, the whole card is the toggle; a second recognizer here would flip it twice.
		if (!folded)
		{
			toggle.GestureRecognizers.Add(new TapGestureRecognizer { Command = new Command(Toggle) });
		}

		return toggle;
	}

	private void Toggle()
	{
		_toggled = !_toggled;
		Rebuild(force: true);

		if (Content is VisualElement view)
		{
			_ = Motion.RevealAsync(view, 0, 180, 0);
		}
	}

	private static View BlockView(
		NoticeBlock block,
		int maxLines)
	{
		Label label =
			TextView(
				block.Spans,
				maxLines);

		if (!block.IsBullet)
		{
			return label;
		}

		var dot =
			new Label
			{
				Text = "\u2022",
				VerticalOptions =
					LayoutOptions.Start
			};

		dot.SetDynamicResource(
			Label.TextColorProperty,
			"InkMuted");

		var row =
			new Grid
			{
				ColumnDefinitions =
				[
					new ColumnDefinition(
						GridLength.Auto),
					new ColumnDefinition(
						GridLength.Star)
				],
				ColumnSpacing = 6
			};

		row.Add(dot, 0);
		row.Add(label, 1);

		return row;
	}

	private static Label TextView(
		IReadOnlyList<NoticeSpan> spans,
		int maxLines)
	{
		var label =
			new Label
			{
				LineBreakMode =
					maxLines > 0
						? LineBreakMode.TailTruncation
						: LineBreakMode.WordWrap,
				MaxLines = maxLines,
				HorizontalOptions =
					LayoutOptions.Fill
			};

		label.SetDynamicResource(
			Label.TextColorProperty,
			"Ink");
		label.SetDynamicResource(
			Label.FontSizeProperty,
			"FontCaption");

		if (spans.All(s => s.Url is null))
		{
			label.Text =
				string.Concat(
					spans.Select(s => s.Text));

			return label;
		}

		var formatted =
			new FormattedString();

		foreach (NoticeSpan part in spans)
		{
			var span =
				new Span
				{
					Text = part.Text
				};

			if (part.Url is { } url
				&& Uri.TryCreate(
					url,
					UriKind.Absolute,
					out Uri? uri))
			{
				span.TextDecorations =
					TextDecorations.Underline;

				span.SetDynamicResource(
					Span.TextColorProperty,
					"Accent");

				span.GestureRecognizers.Add(
					new TapGestureRecognizer
					{
						Command =
							new Command(
								async () =>
									await OpenAsync(uri))
					});
			}

			formatted.Spans.Add(span);
		}

		label.FormattedText = formatted;

		return label;
	}

	private static async Task OpenAsync(Uri uri)
	{
		try
		{
			await Launcher.Default.OpenAsync(uri);
		}
		catch (Exception ex)
		{
			DiagnosticLog.Write(
				$"[NOTICE LINK] Failed to open {uri}: {ex.Message}");
		}
	}
}