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
		Bind(_vm = vm);
	}

	protected override void OnDisappearing()
	{
		_vm.Fold();

		base.OnDisappearing();
	}
}
