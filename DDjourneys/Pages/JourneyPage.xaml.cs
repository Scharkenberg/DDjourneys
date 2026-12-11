using CommunityToolkit.Maui;
using CommunityToolkit.Maui.Core;
using CommunityToolkit.Maui.Extensions;
using CommunityToolkit.Maui.Views;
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

	protected override void OnNavigatedFrom(
		NavigatedFromEventArgs args)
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
	/// Only the text column of a row slides in; the rail and node column stays put, so the
	/// timeline line never appears broken while rows stagger in.
	/// </summary>
	private void RowLoaded(object? sender, EventArgs e)
	{
		// Only the stops a tap unfolds wave in. The rest of the timeline appears in place: a refresh or a new
		// journey re-running the wave over every row looked restless and cost two animations per row.
		if (!Motion.Enabled || sender is not Grid grid || grid.BindingContext is not IntermediateRow)
		{
			return;
		}

		// The wave runs from the ride down: its position among the stops unfolded together.
		int position = 0;

		if (grid.Parent is Layout layout)
		{
			int index = layout.IndexOf(grid);

			while (index - position - 1 >= 0
				&& layout[index - position - 1] is BindableObject { BindingContext: IntermediateRow })
			{
				position++;
			}
		}

		int delay = Math.Min(position, 8) * 30;

		foreach (IView child in grid.Children.ToArray())
		{
			if (child is VisualElement element && Grid.GetColumn(element) != 1)
			{
				_ = Motion.RevealAsync(element, delay, 240, 8);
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

	private static async Task<string?> ShowSharePopupAsync(ContentPage page, string[] options)
	{
		var popup = new JourneySharePopup(page, options[0], options[1], options[2]);

		IPopupResult<string?> result =
			await page.ShowPopupAsync<string?>(
				popup,
				new PopupOptions
				{
					CanBeDismissedByTappingOutsideOfPopup = true,
					PageOverlayColor = Colors.Black.WithAlpha(0.45f),

					// The sheet draws its own shape, stroke and surface.
					Shape = null,
					Shadow = null
				},
				CancellationToken.None);

		return result.WasDismissedByTappingOutsideOfPopup
			? null
			: result.Result;
	}
}
