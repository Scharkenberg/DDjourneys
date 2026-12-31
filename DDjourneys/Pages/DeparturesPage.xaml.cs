using DDjourneys.Controls;
using DDjourneys.Localization;
using DDjourneys.Support;
using Location = DDjourneys.Core.Models.Location;

namespace DDjourneys.Pages;

public partial class DeparturesPage : PanePage, IQueryAttributable
{
	private static readonly TimeSpan RefreshInterval = TimeSpan.FromSeconds(30);

	private readonly DeparturesViewModel _vm;
	private PageTimer? _timer;

	public DeparturesPage(DeparturesViewModel vm)
	{
		InitializeComponent();
		Motion.Prepare(this);

		BindingContext = _vm = vm;

		Narrow.WhenLow(StopBlock, FitHeight);
		Narrow.WhenTiny(LineCard, tiny => _vm.IsTiny = tiny);
		Narrow.WhenStacked(LineRow, stacked =>
		{
			_cramped = stacked;
			ShowStopActions();
		});
		vm.PropertyChanged += (_, e) =>
		{
			if (e.PropertyName == nameof(DeparturesViewModel.StopName) && vm.IsLow) FitHeight(low: true);
		};

		LiveRow.Command = new Command(() => _ = NavigateAsync(Routes.Vehicles, []));

		// The stop name scrolls sideways; on Android the scroller keeps the tap from the row, so it is forwarded.
		StopLine.Tapped += (_, _) => vm.PickStopCommand.Execute(null);

		// A ride opened beside the board narrows it: the picked line stays in view.
		LineRow.SizeChanged += (_, _) => ShowPicked(false);

		// Another stop was chosen further down (nearby, recent): its board starts at the top.
		vm.ScrollToTop = () => _ = PageScroll.ScrollToAsync(0, 0, false);

		vm.OpenPlaceSearch = () => NavigateAsync(Routes.PlaceSearch, Routes.Pick(Routes.TargetDepartures));

		vm.OpenRun = departure => NavigateAsync(Routes.Run,
			new ShellNavigationQueryParameters { [Routes.DepartureData] = departure });

		vm.OpenChanges = departure =>
			NavigateAsync(
				Routes.Disruptions,
				string.IsNullOrWhiteSpace(departure.Line.Name)
					? new ShellNavigationQueryParameters
					{
						[Routes.ChangeIds] = string.Join(',', departure.RouteChangeIds)
					}
					: new ShellNavigationQueryParameters { [Routes.LineName] = departure.Line.Name });
	}

	/// <summary>Once the stop has gone up out of sight the header says which one it is.</summary>
	private void PageScrolled(object? sender, ScrolledEventArgs e) =>
		Say(_vm.IsLow || (_vm.HasStop && e.ScrollY > StopBlock.Height / 2) ? _vm.StopName : null);

	private ChipButton? _picked;

	private void LineClicked(object? sender, EventArgs e)
	{
		_picked = sender as ChipButton;
		ShowPicked(Motion.Enabled);
	}

	/// <summary>A line picked at the row's edge comes into view whole, clear of the end that fades out (20).</summary>
	private void ShowPicked(bool animated)
	{
		if (_picked is not { Parent: not null } chip) return;

		const double Clear = 24;
		double left = chip.X;

		for (Element? around = chip.Parent; around is VisualElement view && around != LineRow; around = around.Parent) left += view.X;

		double to = Math.Max(Math.Min(LineRow.ScrollX, left - Clear), left + chip.Width + Clear - LineRow.Width);
		to = Math.Clamp(to, 0, Math.Max(0, LineRow.ContentSize.Width - LineRow.Width));

		if (Math.Abs(to - LineRow.ScrollX) > 1) _ = LineRow.ScrollToAsync(to, 0, animated);
	}

	private IconButton[]? _stopActions;

	/// <summary>
	/// A phone on its side: the controls above the board left one departure to see. The stop is the title there, its
	/// buttons stand in the title row, and date and time come when asked for.
	/// </summary>
	private void FitHeight(bool low)
	{
		_vm.IsLow = low;
		StopCard.IsVisible = !low;

		if (low && _stopActions is null)
		{
			IconButton pick = new() { Glyph = IconGlyph.Search, Command = _vm.PickStopCommand };
			IconButton locate = new() { Glyph = IconGlyph.Locate, Command = _vm.LocateCommand };
			IconButton map = new() { Glyph = IconGlyph.Map };
			IconButton share = new() { Glyph = IconGlyph.Share };

			map.Clicked += MapClicked;
			share.Clicked += ShareClicked;

			LocalizationService words = LocalizationService.Current;
			pick.SetBinding(SemanticProperties.DescriptionProperty, static (LocalizationService l) => l.CurrentStrings.Departures.ChooseStop, source: words);
			locate.SetBinding(SemanticProperties.DescriptionProperty, static (LocalizationService l) => l.CurrentStrings.Departures.UseMyLocation, source: words);
			map.SetBinding(SemanticProperties.DescriptionProperty, static (LocalizationService l) => l.CurrentStrings.Extras.MapPickOnMap, source: words);
			share.SetBinding(SemanticProperties.DescriptionProperty, static (LocalizationService l) => l.CurrentStrings.Extras.ShareStop, source: words);

			_stopActions = [pick, locate, map, share];
			foreach (IconButton button in _stopActions) HeaderActions.Add(button);
		}

		ShowStopActions();

		Say(low ? _vm.StopName : null);
	}

	private bool _cramped;

	/// <summary>In a very narrow pane four buttons cut the stop's name to a few letters: the search offers the position too.</summary>
	private void ShowStopActions()
	{
		foreach (IconButton button in _stopActions ?? [])
		{
			button.IsVisible = _vm.IsLow && button.Glyph switch
			{
				IconGlyph.Share => _vm.HasStop,
				IconGlyph.Locate => !_cramped,
				_ => true
			};
		}
	}

	/// <summary>The map in pick mode: a tapped stop becomes the stop of the board.</summary>
	private void MapClicked(object? sender, EventArgs e) =>
		_ = NavigateAsync(Routes.Map, Routes.Pick(Routes.TargetDepartures, onMap: true));

	/// <summary>Shares the stop of the board: the sheet with the QR code, the text and the links.</summary>
	private void ShareClicked(object? sender, EventArgs e)
	{
		if (_vm.Stop is { } stop)
		{
			_ = StopSharePopup.ShowAsync(DialogPage, stop);
		}
	}

	/// <summary>The quick action "departures from here": locates the device; the nearest stop becomes the stop.</summary>
	public void StartHere() => _vm.LocateCommand.Execute(null);

	public void ApplyQueryAttributes(IDictionary<string, object> query)
	{
		if (Routes.Picked(query, Routes.TargetDepartures) is { } place)
		{
			_vm.SetStop(place);

			return;
		}

		if (query.TryGetValue(Routes.Stop, out object? stop) && stop is Location opened)
		{
			// From a request of another app: arrivals and a time, set before the stop loads the board.
			if (query.TryGetValue(Routes.BoardArrivals, out object? arrivals)
				&& arrivals is bool showArrivals)
			{
				_vm.ApplyBoard(showArrivals, query.TryGetValue(Routes.BoardTime, out object? boardTime) ? boardTime as DateTime? : null);
			}

			_vm.SetStop(opened);
		}
	}

	protected override void OnAppearing()
	{
		base.OnAppearing();
		Motion.EnterPage(this);

		_vm.RefreshQuickPicks();

		AppVisibility.Changed += OnWindowVisibility;

		// Keep the board current while it is on screen; the timer stops when the page is left, and while
		// a wide window hides the board behind deeper panes of its own chain (OnOwnVisibility).
		_timer ??= CreateTimer();

		if (IsOwnVisible)
		{
			_timer.Start();
		}

		if (_vm.HasStop)
		{
			_ = _vm.RefreshAsync(silent: true);
		}
	}

	protected override void OnDisappearing()
	{
		_timer?.Stop();
		AppVisibility.Changed -= OnWindowVisibility;
		base.OnDisappearing();
	}

	/// <summary>The window came back from minimised or hidden: the board is current again at once, and the
	/// timer runs again (a hidden board or a hidden window each leave it stopped).</summary>
	private void OnWindowVisibility(object? sender, EventArgs e)
	{
		if (AppVisibility.IsShown && IsOwnVisible)
		{
			_timer?.Start();

			if (_vm.HasStop)
			{
				_ = _vm.RefreshAsync(silent: true);
			}
		}
	}

	/// <summary>A wide window can hide the board behind deeper panes of the page's own chain, without the page
	/// being left: the refresh waits until the board is in view again, and catches up at once when it returns.</summary>
	protected override void OnOwnVisibility(bool shown)
	{
		if (!shown)
		{
			_timer?.Stop();

			return;
		}

		if (AppVisibility.IsShown)
		{
			_timer?.Start();

			if (_vm.HasStop)
			{
				_ = _vm.RefreshAsync(silent: true);
			}
		}
	}

	private PageTimer CreateTimer() =>
		new(Dispatcher, RefreshInterval, () =>
		{
			if (_vm.HasStop && AppVisibility.IsShown)
			{
				_ = _vm.RefreshAsync(silent: true);
			}
		});
}
