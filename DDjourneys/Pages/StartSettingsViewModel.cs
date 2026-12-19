using DDjourneys.Support;

namespace DDjourneys.Pages;

/// <summary>What the app opens on: the start screen (the planner or, on the phone, the map tab) and the input mode (the start search at once).</summary>
public sealed partial class StartSettingsViewModel : DisposableViewModel
{
	private readonly AppSettings _settings;

	public StartSettingsViewModel(AppSettings settings)
	{
		_settings = settings;

		SelectPlannerCommand = new Command(() => SelectScreen(StartScreen.Planner));
		SelectMapCommand = new Command(() => SelectScreen(StartScreen.Map));
	}

	public Command SelectPlannerCommand { get; }

	public Command SelectMapCommand { get; }

	/// <summary>The app has tabs (the phone), so the start screen can be chosen; everywhere else the planner always opens.</summary>
	public bool HasTabs => TabRoots.Enabled;

	public bool StartOnPlanner => _settings.StartScreen != StartScreen.Map;

	public bool StartOnMap => !StartOnPlanner;

	public bool InputMode
	{
		get => _settings.StartInput;
		set
		{
			_settings.StartInput = value;
			OnPropertyChanged();
		}
	}

	public void Refresh() => Notify(nameof(StartOnPlanner), nameof(StartOnMap), nameof(InputMode));

	private void SelectScreen(StartScreen screen)
	{
		_settings.StartScreen = screen;
		Refresh();
	}
}
