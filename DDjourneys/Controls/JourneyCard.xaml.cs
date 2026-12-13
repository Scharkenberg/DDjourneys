namespace DDjourneys.Controls;

public partial class JourneyCard : ContentView
{
	public JourneyCard()
	{
		InitializeComponent();

		FromStop.Tapped += OnEndpointTapped;
		ToStop.Tapped += OnEndpointTapped;
	}

	// The four action buttons (PDF, hand-over, pause, follow), in the order they stand before the map button.
	private IconButton[]? _actions;

	private Support.JourneyCardModel? _model;

	protected override void OnBindingContextChanged()
	{
		base.OnBindingContextChanged();

		// The simple block exists only on a card that shows it; simple mode can switch while the card is shown.
		_model?.PropertyChanged -= OnModelChanged;
		_model = BindingContext as Support.JourneyCardModel;
		_model?.PropertyChanged += OnModelChanged;
		EnsureSimpleBlock();

		if (BindingContext is not Support.JourneyCardModel { Actions: { } actions })
		{
			// A card without actions (results list): none are built; a reused card hides the ones it has.
			if (_actions is not null)
			{
				foreach (IconButton button in _actions)
				{
					button.RemoveBinding(IsVisibleProperty);
					button.IsVisible = false;
				}
			}

			return;
		}

		if (_actions is null)
		{
			_actions = [new IconButton(), new IconButton(), new IconButton(), new IconButton()];

			// Before the map button, which closes the row.
			int at = Math.Max(0, ActionRow.Children.Count - 1);

			foreach (IconButton button in _actions)
			{
				button.SetDynamicResource(IconButton.TargetSizeProperty, "HitIconTight");
				ActionRow.Children.Insert(at++, button);
			}
		}

		IconButton pdf = _actions[0], handOff = _actions[1], pause = _actions[2], follow = _actions[3];

		pdf.Glyph = IconGlyph.Document;
		pdf.SetBinding(IconButton.CommandProperty, static (Support.JourneyActions a) => a.PdfCommand, source: actions);
		pdf.SetBinding(IsVisibleProperty, static (Support.JourneyActions a) => a.HasPdf, source: actions);
		pdf.SetBinding(SemanticProperties.DescriptionProperty, static (Support.JourneyActions a) => a.PdfDescription, source: actions);

		handOff.Glyph = IconGlyph.External;
		handOff.SetBinding(IconButton.CommandProperty, static (Support.JourneyActions a) => a.HandOffCommand, source: actions);
		handOff.SetBinding(IsVisibleProperty, static (Support.JourneyActions a) => a.HasHandOff, source: actions);
		handOff.SetBinding(SemanticProperties.DescriptionProperty, static (Support.JourneyActions a) => a.HandOffDescription, source: actions);

		pause.SetBinding(IconButton.CommandProperty, static (Support.JourneyActions a) => a.PauseCommand, source: actions);
		pause.SetBinding(IconButton.GlyphProperty, static (Support.JourneyActions a) => a.PauseGlyph, source: actions);
		pause.SetBinding(IsVisibleProperty, static (Support.JourneyActions a) => a.ShowPause, source: actions);
		pause.SetBinding(SemanticProperties.DescriptionProperty, static (Support.JourneyActions a) => a.PauseDescription, source: actions);

		follow.SetBinding(IconButton.CommandProperty, static (Support.JourneyActions a) => a.FollowCommand, source: actions);
		follow.SetBinding(IconButton.GlyphProperty, static (Support.JourneyActions a) => a.FollowGlyph, source: actions);
		follow.SetBinding(IsVisibleProperty, static (Support.JourneyActions a) => a.CanFollow, source: actions);
		follow.SetBinding(SemanticProperties.DescriptionProperty, static (Support.JourneyActions a) => a.FollowDescription, source: actions);
	}

	private void OnModelChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
	{
		if (e.PropertyName == nameof(Support.JourneyCardModel.Simple))
		{
			EnsureSimpleBlock();
		}
	}

	private void EnsureSimpleBlock()
	{
		if (_model is { Simple: true } && SimpleSlot.Content is null)
		{
			SimpleSlot.Content = (View)((DataTemplate)Resources["SimpleBlock"]).CreateContent();
		}
	}

	/// <summary>A tap on an endpoint name, which scrolls and therefore keeps the tap from the card on Android.</summary>
	public event EventHandler<TappedEventArgs>? EndpointTapped;

	private long _lastTap;

	private void OnEndpointTapped(object? sender, EventArgs e) => Forward();

	/// <summary>The legs line (it scrolls, so on Android it takes the tap from the card) counts as a tap on the card.</summary>
	private void OnLegsTapped(object? sender, TappedEventArgs e) => Forward();

	private void Forward()
	{
		// Scroller and line may both report the same tap.
		long now = Environment.TickCount64;

		if (now - _lastTap < 400)
		{
			return;
		}

		_lastTap = now;
		EndpointTapped?.Invoke(this, new TappedEventArgs(null));
	}
}
