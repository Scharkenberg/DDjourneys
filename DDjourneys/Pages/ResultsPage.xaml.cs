using DDjourneys.Localization;
using DDjourneys.Support;

namespace DDjourneys.Pages;

public partial class ResultsPage : PanePage
{
	private readonly ResultsViewModel _vm;
	private readonly LocalizationService _localization;
	private PageTimer? _clock;

	public ResultsPage(ResultsViewModel vm)
	{
		InitializeComponent();
		PageSides.Widen(Area);
		Motion.Prepare(this);

		_localization = LocalizationService.Current;
		BindingContext = _vm = vm;

		Search.SizeChanged += (_, _) => StatusStack.Margin = new Thickness(0, Search.Margin.Top + Search.Height + (Nudge.AboveList.Bottom > 0 ? Nudge.AboveList.Bottom : Density.Profile.SpaceM), 0, 0);

		vm.OpenJourney = journey =>
		{
			var parameters = new ShellNavigationQueryParameters { [Routes.JourneyData] = journey };

			if (vm.Query is { } query)
			{
				parameters[Routes.Query] = query;
			}

			return Panes.GoToAsync(Routes.Journey, parameters, this);
		};

		vm.ShowError = message => DisplayAlertAsync(_localization.CurrentStrings.Results.Title,
			message, _localization.CurrentStrings.Common.Ok);
	}

	protected override void OnAppearing()
	{
		base.OnAppearing();

		// Between the cards of every page the same room.
		Gaps.ItemSpacing = Density.Profile.SpaceM;

		_clock ??= new PageTimer(Dispatcher, TimeSpan.FromSeconds(30), () =>
		{
			if (AppVisibility.IsShown && IsOwnVisible) _vm.Tick();
		});
		_clock.Start();
		_vm.Tick();

		Motion.EnterPage(this);
	}

	protected override void OnDisappearing()
	{
		_clock?.Stop();
		base.OnDisappearing();
	}

	protected override void OnBeside(PanePage? next) => _vm.MarkOpened(next is JourneyPage);

	/// <summary>Only a search whose page is gone is stopped: one that is merely covered finishes, or the list would be found empty on return.</summary>
	protected override void OnLeftForGood()
	{
		_vm.Cancel();
		base.OnLeftForGood();
	}

	private void JourneyTapped(object? sender, TappedEventArgs e)
	{
		// The one that is open stands beside the list already.
		if (sender is BindableObject { BindingContext: JourneyCardModel { IsOpen: false } model })
		{
			_vm.OpenJourneyCommand.Execute(model.Journey);
		}
	}
}