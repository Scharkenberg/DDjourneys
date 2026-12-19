using DDjourneys.Support;

namespace DDjourneys.Pages;

public partial class RoutingSettingsPage : PlainPage
{
	public RoutingSettingsPage(RoutingSettingsViewModel vm)
	{
		InitializeComponent();
		Bind(vm);
	}
}
