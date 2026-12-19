using DDjourneys.Support;

namespace DDjourneys.Pages;

public partial class DisruptionsPage : PlainPage
{
	// Shell hands the navigation query to the BindingContext (IQueryAttributable).
	public DisruptionsPage(DisruptionsViewModel vm)
	{
		InitializeComponent();
		Bind(vm);
	}

	protected override bool Cascade => false;
}
