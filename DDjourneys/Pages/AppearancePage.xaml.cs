using DDjourneys.Support;

namespace DDjourneys.Pages;

public partial class AppearancePage : PlainPage
{
	private readonly AppearanceViewModel _vm;

	public AppearancePage(AppearanceViewModel vm)
	{
		InitializeComponent();
		Bind(_vm = vm);
	}

	protected override void OnAppearing()
	{
		_vm.Refresh();
		base.OnAppearing();
	}
}
