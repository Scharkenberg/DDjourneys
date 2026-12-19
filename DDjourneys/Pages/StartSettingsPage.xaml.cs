using DDjourneys.Support;

namespace DDjourneys.Pages;

public partial class StartSettingsPage : PlainPage
{
	private readonly StartSettingsViewModel _vm;

	public StartSettingsPage(StartSettingsViewModel vm)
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
