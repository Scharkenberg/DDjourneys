using DDjourneys.Support;
using Location = DDjourneys.Core.Models.Location;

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
		if (query.TryGetValue(Routes.SelectedPlace, out object? picked)
			&& picked is Location place
			&& query.TryGetValue(Routes.Target, out object? purpose)
			&& purpose is string name
			&& name == Routes.TargetStart)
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
