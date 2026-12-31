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

		Search.SizeChanged += (_, _) => StatusStack.Margin = new Thickness(0, Search.Margin.Top + Search.Height + Narrow.Spacing(Area.Width).SpaceM, 0, 0);
		// Between the cards of every page the same room, in a narrow pane too.
		Area.SizeChanged += (_, _) => FitGaps();
		// Before the list is made: another spacing later builds its layout and every card again.
		FitGaps();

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

		FitGaps();

		_clock ??= new PageTimer(Dispatcher, TimeSpan.FromSeconds(30), () =>
		{
			if (AppVisibility.IsShown && IsOwnVisible) _vm.Tick();
		});
		_clock.Start();
		_vm.Tick();

		Motion.EnterPage(this);
	}

	private void FitGaps()
	{
		double gap = Narrow.Spacing(Area.Width > 0 ? Area.Width : double.PositiveInfinity).SpaceM;
		Gaps.ItemSpacing = gap;

		if (Nudge.AboveList.Bottom == 0) return;

		// The first card stands level with the one of the journey beside it.
		Top.Padding = new Thickness(0, 0, 0, gap);
		Bottom.Margin = new Thickness(0, gap, 0, Nudge.BelowList.Bottom);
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