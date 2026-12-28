using DDjourneys.Localization;
using DDjourneys.Support;

namespace DDjourneys.Pages;

public partial class ResultsPage : PanePage
{
	private readonly ResultsViewModel _vm;
	private readonly LocalizationService _localization;

	public ResultsPage(ResultsViewModel vm)
	{
		InitializeComponent();
		Motion.Prepare(this);

		_localization = LocalizationService.Current;
		BindingContext = _vm = vm;

		Search.SizeChanged += (_, _) => StatusStack.Margin = new Thickness(0, Search.Margin.Top + Search.Height + 60, 0, 0);

		vm.OpenJourney = journey =>
		{
			var parameters = new ShellNavigationQueryParameters { [Routes.JourneyData] = journey };

			if (vm.Query is { } query)
			{
				parameters[Routes.Query] = query;
			}

			return Panes.GoToAsync(Routes.Journey, parameters, this);
		};

		vm.ShowError = message => DisplayAlertAsync(_localization.CurrentStrings.Common.CouldNotOpenJourney,
			message, _localization.CurrentStrings.Common.Ok);
	}

	protected override void OnAppearing()
	{
		base.OnAppearing();
		Motion.EnterPage(this);
	}

	protected internal override void OnLeftUnseen()
	{
		_vm.Cancel();
		base.OnLeftUnseen();
	}

	protected override void OnNavigatedFrom(NavigatedFromEventArgs args)
	{
		base.OnNavigatedFrom(args);

		// Only a search whose page is gone is stopped: one that is merely covered (a page on top, another
		// tab) finishes, or the list would be found empty and without a word on return.
		if (args.DestinationPage is not JourneyPage
			&& !Panes.IsRearranging
			&& PageTeardown.IsLeavingForGood(args, this))
		{
			_vm.Cancel();
		}

		LeaveIfGone(args);
	}

	private void JourneyTapped(object? sender, TappedEventArgs e)
	{
		if (sender is BindableObject { BindingContext: JourneyCardModel model })
		{
			_vm.OpenJourneyCommand.Execute(model.Journey);
		}
	}
}