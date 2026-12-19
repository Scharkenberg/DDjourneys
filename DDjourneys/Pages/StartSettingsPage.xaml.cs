using DDjourneys.Support;

namespace DDjourneys.Pages;

public partial class StartSettingsPage : PlainPage, IQueryAttributable
{
	private readonly StartSettingsViewModel _vm;

	public StartSettingsPage(StartSettingsViewModel vm)
	{
		InitializeComponent();
		Bind(_vm = vm);
	}

	public void ApplyQueryAttributes(IDictionary<string, object> query)
	{
		if (Routes.Picked(query, Routes.TargetStart) is { } place)
		{
			_vm.SetPlace(place);
		}
	}

	protected override void OnAppearing()
	{
		_vm.Refresh();
		base.OnAppearing();
	}
}
