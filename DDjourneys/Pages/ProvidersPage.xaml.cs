using DDjourneys.Support;

namespace DDjourneys.Pages;

public partial class ProvidersPage : PlainPage
{
	public ProvidersPage(ProvidersViewModel vm)
	{
		InitializeComponent();
		Bind(vm);
	}
}
