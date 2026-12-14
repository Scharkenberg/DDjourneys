namespace DDjourneys.Controls;

public partial class JourneyCard : ContentView
{
	public JourneyCard()
	{
		InitializeComponent();

		// Each shape is built only for a card that shows it, and the one the current mode needs is built here, before
		// the card is bound: a card in a list gets its children up front, and a simple card carries no hidden detail.
		EnsureBlocks(Support.SimpleMode.Current.IsOn);
	}

	// The three action buttons of the journey page (PDF, hand-over, pause), in the order they stand before the bell.
	private IconButton[]? _actions;

	private Support.JourneyCardModel? _model;

	protected override void OnBindingContextChanged()
	{
		base.OnBindingContextChanged();

		// Simple mode can switch while the card is shown: the other shape is built when it is first needed.
		_model?.PropertyChanged -= OnModelChanged;
		_model = BindingContext as Support.JourneyCardModel;
		_model?.PropertyChanged += OnModelChanged;

		if (_model is not null)
		{
			EnsureBlocks(_model.Simple);
		}

		if (BindingContext is not Support.JourneyCardModel { Actions: { } actions }
			|| (actions.PdfCommand is null && actions.HandOffCommand is null && actions.PauseCommand is null))
		{
			// A card whose actions are the bell alone, or none (results list): nothing is built - a card in a
			// list never gets children while it is bound; a reused card hides the ones it has.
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
			_actions = [new IconButton(), new IconButton(), new IconButton()];

			// Before the bell and the map button, which close the row.
			int at = Math.Max(0, ActionRow.Children.Count - 2);

			foreach (IconButton button in _actions)
			{
				button.SetDynamicResource(IconButton.TargetSizeProperty, "HitIconTight");
				ActionRow.Children.Insert(at++, button);
			}
		}

		IconButton pdf = _actions[0], handOff = _actions[1], pause = _actions[2];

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

	}

	private void OnModelChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
	{
		if (e.PropertyName == nameof(Support.JourneyCardModel.Simple) && _model is not null)
		{
			EnsureBlocks(_model.Simple);
		}
	}

	private void EnsureBlocks(bool simple)
	{
		ContentView slot = simple ? SimpleSlot : DetailedSlot;

		slot.Content ??= (View)((DataTemplate)Resources[simple ? "SimpleBlock" : "DetailedBlock"]).CreateContent();
	}

	/// <summary>A tap on an endpoint name, which scrolls and therefore keeps the tap from the card on Android.</summary>
	public event EventHandler<TappedEventArgs>? EndpointTapped;

	private long _lastTap;

	// Wired in the DetailedBlock template (the endpoint names).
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
