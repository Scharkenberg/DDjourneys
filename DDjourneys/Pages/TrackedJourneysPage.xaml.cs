using DDjourneys.Core.Diagnostics;
using DDjourneys.Localization;
using DDjourneys.Support;

namespace DDjourneys.Pages;

public partial class TrackedJourneysPage : PanePage
{
	private static readonly TimeSpan ScrollDelay = TimeSpan.FromMilliseconds(350);
	private const int MaxScrollAttempts = 20;

	private readonly TrackedJourneysViewModel _vm;

	private string? _scrollTarget;

	public TrackedJourneysPage(TrackedJourneysViewModel vm)
	{
		InitializeComponent();
		Motion.Prepare(this);
		HoldBackAfter(2);

		BindingContext = _vm = vm;

		vm.Confirm = (title, message) =>
		{
			CommonStrings common = LocalizationService.Current.CurrentStrings.Common;

			return DisplayAlertAsync(title, message, common.Ok, common.Cancel);
		};

		vm.FocusRequested += OnFocusRequested;
	}

	/// <summary>Opens and shows one followed journey (from a notification while the page is open).</summary>
	public void Focus(string? planId) => _vm.Focus(planId);

	protected override void OnLeftForGood()
	{
		_vm.FocusRequested -= OnFocusRequested;

		base.OnLeftForGood();
	}

	/// <summary>A new instance took over the view model: this page stops listening, the view model lives on.</summary>
	protected override void OnRetired()
	{
		_vm.FocusRequested -= OnFocusRequested;
		_vm.Confirm = null;
	}

	protected override void OnAppearing()
	{
		base.OnAppearing();

		if (IsOwnVisible) _vm.StartObserving();

		Motion.EnterPage(this);

		ScheduleScroll();
	}

	protected override void OnDisappearing()
	{
		_vm.StopObserving();

		base.OnDisappearing();
	}

	/// <summary>Behind deeper panes nobody sees the page: its clock and its requests rest.</summary>
	protected override void OnOwnVisibility(bool shown)
	{
		if (shown) _vm.StartObserving();
		else _vm.StopObserving();
	}

	private void OnFocusRequested(object? sender, string planId)
	{
		_scrollTarget = planId;

		ScheduleScroll();
	}

	/// <summary>The rows are rebuilt and laid out asynchronously; scroll once they exist.</summary>
	private void ScheduleScroll()
	{
		if (_scrollTarget is null) return;

		_ = ScrollToTargetAsync();
	}

	private async Task ScrollToTargetAsync()
	{
		try
		{
			for (int attempt = 0; attempt <= MaxScrollAttempts && _scrollTarget is { } target; attempt++)
			{
				if (attempt > 0) await Task.Delay(ScrollDelay);

				Element? card = !Scroller.IsLoaded ? null
					: Scroller.GetVisualTreeDescendants().OfType<Border>().FirstOrDefault(border => border.ClassId == target);

				if (card is null) continue;

				_scrollTarget = null;
				await Scroller.ScrollToAsync(card, ScrollToPosition.Start, Motion.Enabled);
			}
		}
		catch (Exception ex)
		{
			DiagnosticLog.Write($"Scrolling to the followed journey failed: {ex.Message}");
		}
	}
}
