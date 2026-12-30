using DDjourneys.Support;

namespace DDjourneys.Pages;

public partial class DisruptionsPage : PlainPage
{
	private readonly DisruptionsViewModel _vm;

	// Shell hands the navigation query to the BindingContext (IQueryAttributable).
	public DisruptionsPage(DisruptionsViewModel vm)
	{
		InitializeComponent();
		PageSides.Widen(Area);

		// As in the place search: beside the keyboard of a phone on its side no disruption was left to see.
		if (!OperatingSystem.IsWindows() && Narrow.IsLow)
		{
			Above.Remove(Field);
			Header.Take(Field);
		}

		Bind(_vm = vm);
	}

	protected override void OnAppearing()
	{
		base.OnAppearing();

		Gaps.ItemSpacing = Density.Profile.SpaceM;
	}

	protected override void OnDisappearing()
	{
		_vm.Fold();

		base.OnDisappearing();
	}
}
