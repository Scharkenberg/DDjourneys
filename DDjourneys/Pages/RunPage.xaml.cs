using DDjourneys.Support;

namespace DDjourneys.Pages;

public partial class RunPage : PanePage
{
	private readonly RunViewModel _vm;
	private PageTimer? _clock;

	// Shell hands the navigation query to the BindingContext (IQueryAttributable).
	public RunPage(RunViewModel vm)
	{
		InitializeComponent();
		Motion.Prepare(this);
		BindingContext = _vm = vm;
	}

	protected override void OnAppearing()
	{
		base.OnAppearing();
		Motion.EnterPage(this);

		_clock ??= new PageTimer(Dispatcher, TimeSpan.FromSeconds(10), () =>
		{
			if (AppVisibility.IsShown && IsOwnVisible) _vm.Tick();
		});

		_clock.Start();
		_vm.Tick();
	}

	protected override void OnDisappearing()
	{
		_clock?.Stop();
		base.OnDisappearing();
	}
}
