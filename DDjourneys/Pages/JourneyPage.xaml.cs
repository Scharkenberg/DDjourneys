using CommunityToolkit.Maui.Core;
using CommunityToolkit.Maui.Extensions;
using DDjourneys.Support;

namespace DDjourneys.Pages;

public partial class JourneyPage : PanePage
{
	private readonly JourneyViewModel _vm;
	private IDispatcherTimer? _clock;

	public JourneyPage(JourneyViewModel vm)
	{
		InitializeComponent();
		Motion.Prepare(this);
		BindingContext = _vm = vm;

		// The notice badge in the card: bring the notices into view.
		vm.ScrollToNotices = () => _ = PageScroll.ScrollToAsync(NoticesBlock, ScrollToPosition.Start, true);

		vm.ChooseShareFormat = (title, cancel, options) => ShowSharePopupAsync(DialogPage, options);
	}

	protected override void OnNavigatedFrom(NavigatedFromEventArgs args)
	{
		base.OnNavigatedFrom(args);

		LeaveIfGone(args);
	}

	protected override void OnAppearing()
	{
		base.OnAppearing();
		_vm.RefreshFromSettings();

		_vm.StartObservingTracking();

		// "In progress" ends with the ride: the rows are asked again every few seconds while the page shows.
		if (_clock is null)
		{
			_clock = Dispatcher.CreateTimer();
			_clock.Interval = TimeSpan.FromSeconds(15);
			_clock.Tick += (_, _) =>
			{
				if (AppVisibility.IsShown)
				{
					_vm.TickClock();
				}
			};
		}

		_clock.Start();
		_vm.TickClock();

		Motion.EnterPage(this);
	}

	protected override void OnDisappearing()
	{
		_clock?.Stop();
		_vm.StopObservingTracking();
		base.OnDisappearing();
	}

	/// <summary>
	/// The stops a tap unfolds fade in (their text column only: the rail stays whole). The rest of the timeline appears
	/// in place.
	/// </summary>
	private void RowLoaded(object? sender, EventArgs e)
	{
		if (!Motion.Enabled || sender is not Grid grid || grid.BindingContext is not IntermediateRow) return;

		foreach (IView child in grid.Children.ToArray())
		{
			if (child is VisualElement element && Grid.GetColumn(element) != 1)
			{
				_ = Motion.RevealAsync(element);
			}
		}
	}

	private void StopsToggled(object? sender, TappedEventArgs e)
	{
		if (sender is BindableObject { BindingContext: LegRow leg })
		{
			_vm.ToggleStopsCommand.Execute(leg);
		}
	}

	private void DirectionsToggled(object? sender, TappedEventArgs e)
	{
		if (sender is BindableObject { BindingContext: WalkPathRow { HasDirections: true } walk })
		{
			_vm.ToggleDirectionsCommand.Execute(walk);
		}
	}

	private void WalkMapClicked(object? sender, EventArgs e)
	{
		if (sender is BindableObject { BindingContext: WalkPathRow walk })
		{
			_vm.WalkMapCommand.Execute(walk);
		}
	}

	private static async Task<string?> ShowSharePopupAsync(ContentPage page, string[] options)
	{
		IPopupResult<string?> result = await page.ShowPopupAsync<string?>(
			new JourneySharePopup(page, options[0], options[1], options[2]), Controls.Sheet.Options(), CancellationToken.None);

		return result.WasDismissedByTappingOutsideOfPopup ? null : result.Result;
	}
}
