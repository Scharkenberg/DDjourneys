using DDjourneys.Core.Diagnostics;
using DDjourneys.Core.Mapping;
using DDjourneys.Support;

namespace DDjourneys.Pages;

public partial class VehiclesPage : PanePage
{
	private readonly VehiclesViewModel _vm;
	private PageTimer? _timer;

	// Shell hands the navigation query to the BindingContext (IQueryAttributable).
	public VehiclesPage(VehiclesViewModel vm)
	{
		InitializeComponent();
		Motion.Prepare(this);
		BindingContext = _vm = vm;

		_vm.SceneChanged += OnSceneChanged;
		_vm.FocusRequested += OnFocusRequested;

		// A new instance on a running view model (window width changed): its map gets the scene with the next tick.
		_vm.RequestScene();
	}

	protected override void OnRetired()
	{
		_vm.SceneChanged -= OnSceneChanged;
		_vm.FocusRequested -= OnFocusRequested;
	}

	private void OnSceneChanged(object? sender, MapScene scene) => _ = Map.ShowAsync(scene);

	// The map is at the top of the page: bring it into view, then centre the vehicle.
	private async void OnFocusRequested(object? sender, string key)
	{
		try
		{
			await Scroller.ScrollToAsync(0, 0, Motion.Enabled);
			await Map.FocusAsync(key);
		}
		catch (Exception ex) { DiagnosticLog.Write($"[Vehicles] focusing {key} failed: {ex.Message}"); }
	}

	protected override void OnAppearing()
	{
		base.OnAppearing();
		Motion.EnterPage(this);

		// A stream that was paused with the page continues now; on the first appearance the vehicles start at once.
		FollowVisibility();
		_vm.StartOnce();

		_timer ??= new PageTimer(Dispatcher, TimeSpan.FromSeconds(2), () =>
		{
			if (AppVisibility.IsShown && IsOwnVisible) _vm.Tick();
		});

		AppVisibility.Changed += OnWindowVisibility;

		_timer.Start();
	}

	private void OnWindowVisibility(object? sender, EventArgs e) => FollowVisibility();

	protected override void OnOwnVisibility(bool shown) => FollowVisibility();

	/// <summary>A hidden window, or a page behind deeper panes, has no use for positions: the stream pauses and resumes with it.</summary>
	private void FollowVisibility()
	{
		if (AppVisibility.IsShown && IsOwnVisible)
		{
			_vm.ResumeStream();
		}
		else
		{
			_vm.PauseStream();
		}
	}

	protected override void OnDisappearing()
	{
		_timer?.Stop();
		AppVisibility.Changed -= OnWindowVisibility;

		// Positions nobody looks at cost battery: the stream pauses until the page is seen again.
		_vm.PauseStream();

		base.OnDisappearing();
	}

	private void FilterCompleted(object? sender, EventArgs e)
	{
		_ = ((Entry)sender!).HideSoftInputAsync(CancellationToken.None);
		_vm.StartCommand.Execute(null);
	}
}
