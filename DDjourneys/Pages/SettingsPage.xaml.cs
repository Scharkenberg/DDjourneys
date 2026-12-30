using DDjourneys.Localization;
using DDjourneys.Support;

namespace DDjourneys.Pages;

public partial class SettingsPage : PlainPage
{
	private readonly SettingsViewModel _vm;

	public SettingsPage(SettingsViewModel vm)
	{
		InitializeComponent();
		Bind(_vm = vm);

		vm.Confirm = title =>
		{
			CommonStrings common = LocalizationService.Current.CurrentStrings.Common;

			return DisplayAlertAsync(title, string.Empty, common.Ok, common.Cancel);
		};
	}

	protected override void OnAppearing()
	{
		_vm.RefreshLog();
		_ = _vm.RefreshCityTilesAsync();
		base.OnAppearing();
	}

	/// <summary>Back in view behind a page opened from it: that page may have changed what stands here.</summary>
	protected override void OnOwnVisibility(bool shown)
	{
		if (!shown) return;

		_vm.RefreshLog();
		_ = _vm.RefreshCityTilesAsync();
	}
}
