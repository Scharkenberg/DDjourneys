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

	private readonly HashSet<int> _toggled = [];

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
				_toggled.Clear();
			}

			Rebuild();
		}
	}

	private void OnLocalizationChanged(
		object? sender,
		System.ComponentModel.PropertyChangedEventArgs e)
	{
		MainThread.BeginInvokeOnMainThread(Rebuild);
	}

	private void Rebuild()
	{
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
				: string.IsNullOrWhiteSpace(Text) ? [] : [Text];

		JourneyStrings strings = _localization.CurrentStrings.Journey;

		var rows = new VerticalStackLayout { Spacing = 0 };
		var spoken = new List<string>();
		bool anyWarning = false;

		for (int i = 0; i < texts.Count; i++)
		{
			IReadOnlyList<NoticeBlock> blocks = NoticeText.Parse(texts[i], Technical);

			if (blocks.Count == 0)
			{
				continue;
			}

			bool warning = NoticeText.SeverityOf(texts[i]) == NoticeSeverity.Warning;
			anyWarning |= warning;

			if (rows.Count > 0)
			{
				var divider = new BoxView { HeightRequest = 1, Margin = new Thickness(26, 0, 0, 0) };
				divider.SetDynamicResource(BoxView.ColorProperty, "Outline");
				rows.Add(divider);
			}

			rows.Add(ItemView(i, blocks, warning, strings));
			spoken.Add($"{(warning ? strings.Warning : strings.Notice)}: {NoticeText.Plain(blocks)}");
		}

		if (rows.Count == 0)
		{
			return null;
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
		SemanticProperties.SetDescription(card, string.Join(". ", spoken));

		return card;
	}

	/// <summary>One notice: glyph, text, and - only when there is more than one line to show - the fold.</summary>
	private Grid ItemView(int index, IReadOnlyList<NoticeBlock> blocks, bool warning, JourneyStrings strings)
	{
		string plain = NoticeText.Plain(blocks);

		bool foldable =
			blocks.Count > 1
			|| plain.Length > FoldableLength
			|| blocks.Any(b => b.Spans.Any(s => s.Url is not null));

		// "Expand notices" decides how foldable notices start; a tap flips one.
		bool open = !foldable || (Expanded != _toggled.Contains(index));
		bool folded = !open;

		var body = new VerticalStackLayout { Spacing = 4, Margin = new Thickness(0, 8, 0, 8) };

		if (folded)
		{
			body.Add(TextView([new NoticeSpan(plain, null)], 1));
		}
		else
		{
			foreach (NoticeBlock block in blocks)
			{
				body.Add(BlockView(block, -1));
			}
		}

		var glyph =
			new Icon
			{
				Glyph = warning ? IconGlyph.Warning : IconGlyph.Info,
				Size = 18,
				VerticalOptions = LayoutOptions.Start,
				Margin = new Thickness(0, 7, 0, 0)
			};

		glyph.SetDynamicResource(Icon.ColorProperty, warning ? "Delay" : "Accent");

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
		row.Add(body, 1);

		if (!foldable)
		{
			body.Margin = new Thickness(0, 8, 12, 8);
			return row;
		}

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
				Padding = new Thickness(0, 9, 0, 0),
				Children = { chevron }
			};

		SemanticProperties.SetDescription(toggle, folded ? strings.ShowFullNotice : strings.ShowLessNotice);
		toggle.GestureRecognizers.Add(new TapGestureRecognizer { Command = new Command(() => Toggle(index)) });
		row.Add(toggle, 2);

		if (folded)
		{
			// Folded, the whole row is the toggle (open, links in the text must stay tappable).
			row.GestureRecognizers.Add(new TapGestureRecognizer { Command = new Command(() => Toggle(index)) });
			Motion.SetFeedback(row, true);
		}

		return row;
	}

	private void Toggle(int index)
	{
		if (!_toggled.Remove(index))
		{
			_toggled.Add(index);
		}

		Rebuild();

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
				FontSize = 14,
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