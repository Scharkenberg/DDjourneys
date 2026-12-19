using DDjourneys.Support;

namespace DDjourneys.Pages;

public partial class SettingsPage : PlainPage
{
	private readonly SettingsViewModel _vm;

	public SettingsPage(SettingsViewModel vm)
	{
		InitializeComponent();
		Bind(_vm = vm);
	}

	protected override void OnAppearing()
	{
		_vm.RefreshAppearance();
		_vm.RefreshProvider();
		_vm.RefreshLog();
		_vm.RefreshDisruptions();
		_ = _vm.RefreshCityTilesAsync();
		base.OnAppearing();
	}
}
