using DDjourneys.Core.Diagnostics;
using DDjourneys.Contract;
using DDjourneys.Controls;
using DDjourneys.Localization;
using DDjourneys.Support;
using Location = DDjourneys.Core.Models.Location;

namespace DDjourneys.Pages;

public partial class PlanPage : PanePage, IQueryAttributable
{
	private readonly PlanViewModel _vm;
	private readonly AppSettings _settings;
	private readonly LocalizationService _localization;

	public PlanPage(PlanViewModel vm, AppSettings settings)
	{
		InitializeComponent();
		Motion.Prepare(this);

		_settings = settings;
		_localization = LocalizationService.Current;
		_vm = vm;

		// Where, when and the search button first: the places and routes under them come after the first frame. In input mode
		// on a phone all of it waits: the search covers the planner then and must not wait for it.
		HoldBackAfter(!_startHandled && DeviceInfo.Idiom == DeviceIdiom.Phone && WantsInputMode() ? 0 : 1);
		Narrow.WhenLow(Question, low => Question.From = low ? 540 : double.PositiveInfinity);
		BindingContext = vm;

		vm.OpenPlaceSearch = isFrom => NavigateAsync(Routes.PlaceSearch, Routes.Pick(null, isFrom));
		vm.OpenViaSearch = () => NavigateAsync(Routes.PlaceSearch, Routes.Pick(Routes.TargetVia));
		vm.OpenHomeSearch = () => NavigateAsync(Routes.PlaceSearch, Routes.Pick(Routes.TargetHome));

		vm.OpenResults = query =>
			NavigateAsync(Routes.Results, new ShellNavigationQueryParameters { [Routes.Query] = query });

		// The names scroll sideways; on Android the scroller keeps the tap from the row, so it is forwarded.
		FromStop.Tapped += (_, _) => FromTapped(FromStop, new TappedEventArgs(null));
		ToStop.Tapped += (_, _) => ToTapped(ToStop, new TappedEventArgs(null));

		vm.Choose = (title, detail, options) => ChoiceSheet.AskChipsAsync(DialogPage, IconGlyph.Clock, title, detail, options);

		vm.Confirm = (title, message) => DisplayAlertAsync(title, message, _localization.CurrentStrings.Common.Ok, _localization.CurrentStrings.Common.Cancel);

		vm.ShowError = message => DisplayAlertAsync(_localization.CurrentStrings.Common.SomethingWentWrong,
			message, _localization.CurrentStrings.Common.Ok);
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

			// Input mode opens straight onto the start search: the planner stays invisible (no entrance,
			// content transparent) until the passenger comes back to it, so it never flashes up first.
			if (WantsInputMode())
			{
				if (Motion.Body(this) is { } content)
				{
					content.Opacity = 0;
				}

				Header.Opacity = 0;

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

	/// <summary>Hidden behind the pages opened from it, and back in view: as if it were left and shown again.</summary>
	protected override void OnOwnVisibility(bool shown)
	{
		if (!shown)
		{
			_clock?.Stop();
			return;
		}

		_vm.Refresh();
		_vm.FollowClock();
		_clock?.Start();
	}

	private PageTimer? _clock;

	/// <summary>The planner's time follows the clock once the clock overtakes it (<see cref="PlanViewModel.FollowClock"/>).</summary>
	private PageTimer CreateClock() =>
		new(Dispatcher, TimeSpan.FromSeconds(10), () =>
		{
			if (AppVisibility.IsShown && IsOwnVisible)
			{
				_vm.FollowClock();
			}
		});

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
			Header.Opacity = 1;

			// The search did not open (or failed): show the planner after all.
			if (Shell.Current?.CurrentPage == this)
			{
				Motion.EnterPage(this);
			}
		}
	}

	/// <summary>The quick action "take me home".</summary>
	public Task TakeMeHomeAsync() => _vm.TakeMeHomeAsync();

	private void FromMapClicked(object? sender, EventArgs e) => _ = OpenMapAsync(true);

	private void ToMapClicked(object? sender, EventArgs e) => _ = OpenMapAsync(false);

	/// <summary>The map in pick mode: the tapped stop or point answers like the place search.</summary>
	private Task OpenMapAsync(bool isFrom) => NavigateAsync(Routes.Map, Routes.Pick(null, isFrom, onMap: true));

	/// <summary>After a hand-over with one end open: asks for the start / the destination.</summary>
	public void PickStart() => _vm.PickFromCommand.Execute(null);

	public void PickDestination() => _vm.PickToCommand.Execute(null);

	/// <summary>An external request (contract): fill the planner and, when asked, search.</summary>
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

	public void ApplyQueryAttributes(IDictionary<string, object> query)
	{
		if (Routes.Picked(query, Routes.TargetVia) is { } stopOver)
		{
			_vm.ViaPicked(stopOver);

			return;
		}

		if (Routes.Picked(query, Routes.TargetHome) is { } home)
		{
			_vm.SetHome(home);

			return;
		}

		if (query.TryGetValue(Routes.UseLocation, out object? useLocation) && useLocation is true)
		{
			// Next loop pass, like a picked place: the search page is still closing.
			Dispatcher.Dispatch(() => _ = _vm.StartFromPositionAsync());

			return;
		}

		if (query.TryGetValue(Routes.SelectedPlace, out object? chosen) && chosen is Location place
			&& query.TryGetValue(Routes.TargetIsFrom, out object? target) && target is bool isFrom)
		{
			if (isFrom)
			{
				_vm.From = place;
			}
			else
			{
				_vm.To = place;
			}

			// Input mode: the position may have found no start (next loop pass: the search page is still closing).
			Dispatcher.Dispatch(() => _ = _vm.ContinueInputModeAsync(isFrom));
		}
	}

	/// <summary>Input mode: the start search goes over into the destination search, with nothing in between.</summary>
	protected internal override ShellNavigationQueryParameters? NextQuestion(IDictionary<string, object> answer)
	{
		bool located = answer.ContainsKey(Routes.UseLocation);

		// For a stopover or the home place.
		if (answer.TryGetValue(Routes.Target, out object? purpose) && purpose is string { Length: > 0 }) return null;

		bool isFrom = located || answer.TryGetValue(Routes.TargetIsFrom, out object? target) && target is true;
		var place = answer.TryGetValue(Routes.SelectedPlace, out object? chosen) ? chosen as Location : null;

		return (located || place is not null) && _vm.NextEnd(place, isFrom) is { } next ? Routes.Pick(null, next) : null;
	}

	private async void DisruptionsClicked(object? sender, EventArgs e) =>
		await NavigateAsync(Routes.Disruptions, [], atEnd: true);

	private async void TrackedClicked(object? sender, EventArgs e) => await NavigateAsync(Routes.Tracked, [], atEnd: true);

	private void SwapClicked(object? sender, EventArgs e)
	{
		if (sender is IconButton swap) Motion.SetTurn(swap, Motion.GetTurn(swap) + 180);
	}

	private void SearchPressed(object? sender, EventArgs e) => Perf.Tap("Search");

	/// <summary>The name of a stopover scrolls sideways like the others: its tap is forwarded on Android.</summary>
	private void ViaNameTapped(object? sender, EventArgs e)
	{
		if (sender is BindableObject { BindingContext: StopoverRow row })
		{
			_vm.EditViaCommand.Execute(row);
		}
	}

	private void FromTapped(object? sender, TappedEventArgs e) => _vm.PickFromCommand.Execute(null);

	private void ToTapped(object? sender, TappedEventArgs e) => _vm.PickToCommand.Execute(null);
}