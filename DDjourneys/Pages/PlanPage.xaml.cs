using DDjourneys.Core.Diagnostics;
using DDjourneys.Contract;
using DDjourneys.Localization;
using DDjourneys.Support;
using Location = DDjourneys.Core.Models.Location;

namespace DDjourneys.Pages;

public partial class PlanPage : PanePage, IQueryAttributable
{
	private readonly PlanViewModel _vm;
	private readonly AppSettings _settings;
	private readonly LocalizationService _localization;

	public PlanPage(
		PlanViewModel vm,
		AppSettings settings)
	{
		InitializeComponent();
		Motion.Prepare(this);

		_settings = settings;
		_localization = LocalizationService.Current;
		BindingContext = _vm = vm;

		vm.OpenPlaceSearch = isFrom =>
			NavigateAsync(
				Routes.PlaceSearch,
				new ShellNavigationQueryParameters
				{
					[Routes.TargetIsFrom] = isFrom
				});

		vm.OpenViaSearch = () =>
			NavigateAsync(
				Routes.PlaceSearch,
				new ShellNavigationQueryParameters
				{
					[Routes.TargetIsFrom] = false,
					[Routes.Target] = Routes.TargetVia
				});

		vm.OpenHomeSearch = () =>
			NavigateAsync(
				Routes.PlaceSearch,
				new ShellNavigationQueryParameters
				{
					[Routes.TargetIsFrom] = false,
					[Routes.Target] = Routes.TargetHome
				});

		vm.OpenResults = query =>
			NavigateAsync(
				Routes.Results,
				new ShellNavigationQueryParameters
				{
					[Routes.Query] = query
				});

		// The names scroll sideways; on Android the scroller keeps the tap from the row, so it is forwarded.
		FromStop.Tapped += (_, _) => FromTapped(FromStop, new TappedEventArgs(null));
		ToStop.Tapped += (_, _) => ToTapped(ToStop, new TappedEventArgs(null));
		ViaStop.Tapped += (_, _) => vm.PickViaCommand.Execute(null);

		vm.ShowError = message =>
			DisplayAlertAsync(
				_localization.CurrentStrings.Common.SomethingWentWrong,
				message,
				_localization.CurrentStrings.Common.Ok);

		// B4: the watched-lines banner leads to the disruptions page (beside this page in a wide window).
		vm.OpenWatchedDisruptions = () =>
			NavigateAsync(
				Routes.Disruptions,
				[]);
	}

	protected override void OnAppearing()
	{
		base.OnAppearing();

		_vm.Refresh();
		_vm.FollowClock();
		_clock ??= CreateClock();
		_clock.Start();

		if (!_startHandled)
		{
			_startHandled = true;

			// Input mode opens straight onto the destination search: the planner stays invisible (no entrance,
			// content transparent) until the passenger comes back to it, so it never flashes up first.
			if (WantsInputMode())
			{
				if (Content is VisualElement content)
				{
					content.Opacity = 0;
				}

				// Next loop pass: the shell finishes showing its first page before the push.
				Dispatcher.Dispatch(() => _ = StartInputModeAsync());

				return;
			}
		}

		Motion.EnterPage(this);
	}

	protected override void OnDisappearing()
	{
		base.OnDisappearing();

		_clock?.Stop();
	}

	private IDispatcherTimer? _clock;

	/// <summary>The planner's time follows the clock once the clock overtakes it (<see cref="PlanViewModel.FollowClock"/>).</summary>
	private IDispatcherTimer CreateClock()
	{
		IDispatcherTimer timer = Dispatcher.CreateTimer();
		timer.Interval = TimeSpan.FromSeconds(10);
		timer.Tick += (_, _) =>
		{
			if (AppVisibility.IsShown)
			{
				_vm.FollowClock();
			}
		};

		return timer;
	}

	/// <summary>Once per start of the app, not each time the planner shows again.</summary>
	private static bool _startHandled;

	/// <summary>
	/// The setting "open in input mode". A request from outside (a link, a quick action, a notification) comes first:
	/// it brings its own destination. A delivered request may have filled the planner already (with the start
	/// screen "map" the planner first appears when such a request brings it into view); the input mode would
	/// write over it. Decided at once - no waiting, the planner must not show first.
	/// </summary>
	private bool WantsInputMode() =>
		_settings.StartInput
		&& !ContractEntry.HasPending
		&& !AppShortcuts.IsBusy
		&& _vm.From is null
		&& _vm.To is null;

	private async Task StartInputModeAsync()
	{
		try
		{
			await _vm.StartInputModeAsync();
		}
		finally
		{
			// The search did not open (or failed): show the planner after all.
			if (Shell.Current?.CurrentPage == this)
			{
				Motion.EnterPage(this);
			}
		}
	}

	/// <summary>An external request (contract): fill the planner and, when asked, search.</summary>
	/// <summary>The quick action "take me home".</summary>
	public Task TakeMeHomeAsync() =>
		_vm.TakeMeHomeAsync();

	private void FromMapClicked(object? sender, EventArgs e) =>
		_ = OpenMapAsync(true);

	private void ToMapClicked(object? sender, EventArgs e) =>
		_ = OpenMapAsync(false);

	/// <summary>The map in pick mode: the tapped stop or point answers like the place search.</summary>
	private Task OpenMapAsync(bool isFrom) =>
		NavigateAsync(
			Routes.Map,
			new ShellNavigationQueryParameters
			{
				[Routes.MapMode] = Routes.MapModePick,
				[Routes.TargetIsFrom] = isFrom
			});

	/// <summary>After a hand-over with one end open: asks for the start / the destination.</summary>
	public void PickStart() =>
		_vm.PickFromCommand.Execute(null);

	public void PickDestination() =>
		_vm.PickToCommand.Execute(null);

	public void ApplyContract(ResolvedPlan plan)
	{
		_vm.ApplyContract(plan);

		if (plan.Search)
		{
			_vm.SearchCommand.Execute(null);
		}
		else if (plan.AskMissing)
		{
			// The short form could not fill an end (no position, no home): the planner asks for it.
			if (plan.From is null)
			{
				PickStart();
			}
			else if (plan.To is null)
			{
				PickDestination();
			}
		}
	}

	public void ApplyQueryAttributes(
		IDictionary<string, object> query)
	{
		if (query.TryGetValue(
				Routes.SelectedPlace,
				out object? picked)
			&& picked is Location stopOver
			&& query.TryGetValue(
				Routes.Target,
				out object? purpose)
			&& purpose is string name
			&& name == Routes.TargetVia)
		{
			_vm.Via = stopOver;

			return;
		}

		if (query.TryGetValue(Routes.SelectedPlace, out object? homePick)
			&& homePick is Location home
			&& query.TryGetValue(Routes.Target, out object? homePurpose)
			&& homePurpose is string homeName
			&& homeName == Routes.TargetHome)
		{
			_vm.SetHome(home);

			return;
		}

		if (query.TryGetValue(
				Routes.SelectedPlace,
				out object? chosen)
			&& chosen is Location place
			&& query.TryGetValue(
				Routes.TargetIsFrom,
				out object? target)
			&& target is bool isFrom)
		{
			if (isFrom)
			{
				_vm.From = place;
			}
			else
			{
				_vm.To = place;
			}

			// Input mode: the other end may still be missing (next loop pass: the search page is still closing).
			Dispatcher.Dispatch(() => _ = _vm.ContinueInputModeAsync(isFrom));
		}
	}

	private async Task NavigateAsync(
		string route,
		ShellNavigationQueryParameters parameters)
	{
		try
		{
			// A page that may stand beside this one opens as a pane in a wide window (see Panes).
			await Panes.GoToAsync(
				route,
				parameters,
				this);
		}
		catch (Exception ex)
		{
			DiagnosticLog.Write(
				$"Navigation to '{route}' failed:\n{ex}");

			await DisplayAlertAsync(
				_localization.CurrentStrings.Common.NavigationError,
				UserError.Text(ex),
				_localization.CurrentStrings.Common.Ok);
		}
	}

	// The three root pages: on the phone the app switches to their tab, everywhere else they are pushed
	// (see TabRoots; none of them pairs as a pane).
	private async void SettingsClicked(
		object? sender,
		EventArgs e) =>
		await TabRoots.OpenAsync(Routes.Settings);

	/// <summary>The map on its own: stops around, tariff zones, park &amp; ride, bikes, vehicles (the layers button).</summary>
	private async void MapClicked(
		object? sender,
		EventArgs e) =>
		await TabRoots.OpenAsync(Routes.Map);

	private async void DeparturesClicked(
		object? sender,
		EventArgs e) =>
		await TabRoots.OpenAsync(Routes.Departures);

	private async void DisruptionsClicked(
		object? sender,
		EventArgs e) =>
		await NavigateAsync(
			Routes.Disruptions,
			[]);

	private async void TrackedClicked(
		object? sender,
		EventArgs e) =>
		await NavigateAsync(
			Routes.Tracked,
			[]);

	private async void SwapClicked(
		object? sender,
		EventArgs e)
	{
		try
		{
			if (sender is VisualElement swap
				&& _settings.Animations)
			{
				await swap.RotateToAsync(
					swap.Rotation + 180,
					220,
					Easing.CubicOut);
			}
		}
		catch (Exception ex)
		{
			DiagnosticLog.Write(
				$"Swap animation skipped: {ex.Message}");
		}
	}

	private void PlaceTapped(
		object? sender,
		TappedEventArgs e)
	{
		if (sender is BindableObject { BindingContext: PlaceChip { Place: var place } })
		{
			if (sender is VisualElement chip)
			{
				_ = Motion.TapAsync(chip);
			}

			_vm.UsePlace(place);
		}
	}

	private void FromTapped(
		object? sender,
		TappedEventArgs e) =>
		_vm.PickFromCommand.Execute(null);

	private void ToTapped(
		object? sender,
		TappedEventArgs e) =>
		_vm.PickToCommand.Execute(null);
}