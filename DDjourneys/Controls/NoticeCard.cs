using DDjourneys.Core.Diagnostics;
using DDjourneys.Localization;
using DDjourneys.Support;
using Microsoft.Maui.Controls.Shapes;

namespace DDjourneys.Controls;

/// <summary>
/// Displays one provider notice richly: severity accent bar and glyph, paragraphs, hanging bullets,
/// tappable links, and a fold for long notices.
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

	private bool _open;
	private bool _openInitialised;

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
			or nameof(Expanded)
			or nameof(Technical))
		{
			if (propertyName == nameof(Expanded)
				|| propertyName == nameof(Text))
			{
				_openInitialised = false;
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
			if (!_openInitialised)
			{
				_open = Expanded;
				_openInitialised = true;
			}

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
		string text = Text ?? string.Empty;

		IReadOnlyList<NoticeBlock> blocks =
			NoticeText.Parse(text, Technical);

		if (blocks.Count == 0)
		{
			return null;
		}

		bool warning =
			NoticeText.SeverityOf(text)
			== NoticeSeverity.Warning;

		string accentKey =
			warning ? "Delay" : "Accent";

		JourneyStrings strings =
			_localization.CurrentStrings.Journey;

		// Every notice folds: folded it is ONE line (the start of its first paragraph) and the whole card is the
		// toggle; open it shows everything, links included, and the chevron folds it again. "Expand notices"
		// decides how notices start.
		bool folded = !_open;

		var body =
			new VerticalStackLayout
			{
				Spacing = 4
			};

		if (folded)
		{
			body.Add(TextView([new NoticeSpan(NoticeText.Plain(blocks), null)], 1));
		}
		else
		{
			foreach (NoticeBlock block in blocks)
			{
				body.Add(BlockView(block, -1));
			}
		}

		var chevron =
			new Icon
			{
				Glyph = folded ? IconGlyph.ChevronDown : IconGlyph.ChevronUp,
				Size = 16,
				VerticalOptions = LayoutOptions.Start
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

		chevron.HorizontalOptions = LayoutOptions.Center;

		SemanticProperties.SetDescription(
			toggle,
			folded
				? strings.ShowFullNotice
				: strings.ShowLessNotice);

		toggle.GestureRecognizers.Add(
			new TapGestureRecognizer
			{
				Command =
					new Command(Toggle)
			});

		var glyph =
			new Icon
			{
				Glyph =
					warning
						? IconGlyph.Warning
						: IconGlyph.Info,
				Size = 18,
				VerticalOptions =
					LayoutOptions.Start
			};

		glyph.SetDynamicResource(
			Icon.ColorProperty,
			accentKey);

		var bar =
			new BoxView
			{
				WidthRequest = 3
			};

		bar.SetDynamicResource(
			BoxView.ColorProperty,
			accentKey);

		var content =
			new Grid
			{
				ColumnDefinitions =
				[
					new ColumnDefinition(3),
					new ColumnDefinition(GridLength.Auto),
					new ColumnDefinition(GridLength.Star),
					new ColumnDefinition(GridLength.Auto)
				],
				ColumnSpacing = 8
			};

		content.Add(bar, 0);

		glyph.Margin =
			new Thickness(
				0,
				7,
				0,
				0);

		content.Add(glyph, 1);

		body.Margin =
			new Thickness(
				0,
				8,
				0,
				8);

		content.Add(body, 2);
		content.Add(toggle, 3);

		var card =
			new Border
			{
				StrokeThickness = 0,
				StrokeShape =
					new RoundRectangle
					{
						CornerRadius =
							new CornerRadius(4)
					},
				Padding = 0,
				Content = content
			};

		card.SetDynamicResource(
			VisualElement.BackgroundColorProperty,
			"Raised");

		if (folded)
		{
			card.GestureRecognizers.Add(new TapGestureRecognizer { Command = new Command(Toggle) });
			Motion.SetFeedback(card, true);
		}

		string prefix =
			warning
				? strings.Warning
				: strings.Notice;

		SemanticProperties.SetDescription(
			card,
			$"{prefix}: {NoticeText.Plain(blocks)}");

		return card;
	}

	private void Toggle()
	{
		_open = !_open;
		Rebuild();

		if (Content is VisualElement view)
		{
			_ = Motion.RevealAsync(
				view,
				0,
				180,
				4);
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