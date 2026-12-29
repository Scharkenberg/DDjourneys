using DDjourneys.Core.Diagnostics;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Input;
using DDjourneys.Contract;
using DDjourneys.Controls;
using DDjourneys.Core.Models;
using DDjourneys.Core.Providers;
using DDjourneys.Core.Providers.Abstractions;
using DDjourneys.Core.Services;
using DDjourneys.Core.Tracking;
using DDjourneys.Localization;
using DDjourneys.Support;
using Location = DDjourneys.Core.Models.Location;

namespace DDjourneys.Pages;

/// <summary>A favourite or recent place as one chip of the quick-pick strip.</summary>
public sealed record PlaceChip(Location Place, bool IsFavourite)
{
	public string Name => StopLabel.NameFor(Place.Name, Place.Place);

	public string City => StopLabel.PlaceFor(Place.Name, Place.Place) ?? string.Empty;

	/// <summary>Takes the place over; called with <see cref="Place"/>.</summary>
	public ICommand? UseCommand { get; init; }

	public IconGlyph Glyph => IsFavourite ? IconGlyph.StarFilled : IconGlyph.History;

	public string Description => StopLabel.Compose(Place);
}

/// <summary>One line of the routes card: a saved route (bookmark) or a recent search (clock), "From → To".</summary>
public sealed record RouteLine(RoutePair Route, SavedRoute? Saved)
{
	/// <summary>The page view model whose commands the row's buttons run (bound directly: no ancestor lookup per row).</summary>
	public PlanViewModel? Owner { get; init; }

	public IconGlyph Glyph => Saved is not null ? IconGlyph.BookmarkFilled : IconGlyph.History;

	public string Text =>
		Saved is { Name: { Length: > 0 } name } && name != Saved.Description
			? name
			: StopoverText.Route(Route.From, Route.Stopovers, Route.To);

	public string Description =>
		string.Join(" → ", (string[])[StopLabel.Compose(Route.From), .. Route.Stopovers.Select(stop => StopLabel.Compose(stop.Place)), StopLabel.Compose(Route.To)]);
}

/// <summary>One stopover of the planner, between start and destination.</summary>
public sealed partial class StopoverRow(PlanViewModel owner, Location place, int minutes) : ObservableObject
{
	/// <summary>The page view model whose commands the row's buttons run (bound directly: no ancestor lookup per row).</summary>
	public PlanViewModel Owner { get; } = owner;

	public Location Place { get; set => SetProperty(ref field, value, [nameof(Name), nameof(City)]); } = place;

	/// <summary>How long to stay there; 1 = no longer than the change takes.</summary>
	public int Minutes { get; set => SetProperty(ref field, value, [nameof(StayText), nameof(StayDescription)]); } = minutes;

	/// <summary>There is a stopover before it to change places with.</summary>
	public bool CanMoveUp { get; set => SetProperty(ref field, value); }

	public string Name => Place.Name;

	public string? City => StopLabel.PlaceFor(Place.Name, Place.Place);

	/// <summary>The stay on its chip; empty without one (the clock stands alone).</summary>
	public string StayText => Minutes > 1 ? StopoverText.Length(Minutes) : string.Empty;

	public string StayDescription
	{
		get
		{
			PlanStrings strings = LocalizationService.Current.CurrentStrings.Plan;

			return $"{strings.Stay} {Name}: {(Minutes > 1 ? StayText : strings.StayNone)}";
		}
	}
}

public sealed partial class PlanViewModel : DisposableViewModel
{
	/// <summary>How many searched connections the planner shows before "show all".</summary>
	private const int CollapsedRoutes = 3;

	private static readonly TimeSpan RolloverGrace = TimeSpan.FromMinutes(30);

	private readonly PlaceStore _store;
	private readonly AppSettings _settings;
	private readonly LocalizationService _localization;
	private readonly LocationService _locations;
	private readonly DeviceLocator _locator;
	private readonly NetworkService _network;

	private DateTime _when;
	private DateTime _clockSeen = Minute(Format.NowLocal());
	private bool _syncing;

	private readonly ProviderRegistry _providers;
	private readonly Lazy<IJourneyTracker> _tracker;
	private string _providerId;

	/// <summary>Whether the platform and the selected provider can follow journeys (shows the entry to the overview).</summary>
	public bool IsTrackingAvailable =>
		_providers.Supports(ProviderCapabilities.Tracking)
		&& (!_tracker.IsValueCreated || _tracker.Value.IsAvailable);

	/// <summary>How many watched lines are affected: the badge on the disruptions icon, empty without any (B4).</summary>
	public string DisruptionBadge
	{
		get;
		private set => SetProperty(ref field, value, [nameof(HasDisruptionBadge), nameof(DisruptionsDescription)]);
	} = string.Empty;

	public bool HasDisruptionBadge => DisruptionBadge.Length > 0;

	/// <summary>What a screen reader says for the icon: the page's name, or the count of affected lines.</summary>
	public string DisruptionsDescription => HasDisruptionBadge
		? string.Format(CultureInfo.CurrentCulture,
			_localization.CurrentStrings.WatchedLines.BannerAffected, DisruptionBadge)
		: _localization.CurrentStrings.Disruptions.Title;

	public PlanViewModel(PlaceStore store, AppSettings settings, Lazy<IJourneyTracker> tracker,
		ProviderRegistry providers, LocationService locations, DeviceLocator locator, NetworkService network)
	{
		// Resolved on first use: building the tracking graph must not delay the first frame.
		_tracker = tracker;
		_providers = providers;
		_providerId = providers.SelectedId;

		_store = store;
		_settings = settings;
		_localization = LocalizationService.Current;
		_locations = locations;
		_locator = locator;
		_network = network;

		Subscribe(() => _store.Changed += OnStoreChanged, () => _store.Changed -= OnStoreChanged);

		// Simple mode hides "add a stopover" (stopovers already set stay, so they can be removed).
		Subscribe(() => SimpleMode.Changed += OnSimpleModeChanged,
			() => SimpleMode.Changed -= OnSimpleModeChanged);

		ListenToLocalization(_localization, RefreshLocalizedProperties);

		PickFromCommand = new AsyncCommand(() => SafeAsync(() => PickAsync(true)));

		PickToCommand = new AsyncCommand(() => SafeAsync(() => PickAsync(false)));

		ToggleFromFavouriteCommand = new Command(() => Safe(() => ToggleFavourite(From)), () => From is not null);

		ToggleToFavouriteCommand = new Command(() => Safe(() => ToggleFavourite(To)), () => To is not null);

		SwapCommand = new Command(() => Safe(Swap));

		AddViaCommand = new AsyncCommand(() => SafeAsync(() => PickViaAsync(null)));

		EditViaCommand = new AsyncCommand<StopoverRow>(row => SafeAsync(() => PickViaAsync(row)));

		StayCommand = new AsyncCommand<StopoverRow>(row => SafeAsync(() => ChooseStayAsync(row)));

		MoveViaUpCommand =
			new Command<StopoverRow>(
				row => Safe(
					() =>
					{
						if (Stopovers.IndexOf(row) is > 0 and int at)
						{
							Stopovers.Move(at, at - 1);
							OnStopoversChanged();
						}
					}));

		RemoveViaCommand =
			new Command<StopoverRow>(
				row => Safe(
					() =>
					{
						if (Stopovers.Remove(row))
						{
							OnStopoversChanged();
						}
					}));

		DepartCommand = new Command(() => IsArrival = false);

		ArriveCommand = new Command(() => IsArrival = true);

		NowCommand = new Command(() => Safe(SetNow));

		NudgeCommand = new Command<string>(minutes => Safe(() => Nudge(minutes)));

		SearchCommand = new AsyncCommand(() => SafeAsync(SearchAsync), () => CanSearch);

		ClearRecentsCommand = new Command(() => Safe(_store.ClearRecents));

		ClearRoutesCommand = new Command(() => Safe(_store.ClearRecentRoutes));

		ToggleRoutesCommand = new Command(() => ShowAllRoutes = !ShowAllRoutes);

		UseLocationFromCommand =
			new AsyncCommand(() => SafeAsync(() => UseLocationAsync(true)), () => !IsLocating);

		UseLocationToCommand =
			new AsyncCommand(() => SafeAsync(() => UseLocationAsync(false)), () => !IsLocating);

		UsePlaceCommand = new Command<Location>(UsePlace);

		SetHomeCommand = new AsyncCommand(() => SafeAsync(SetHomeAsync), () => !IsLocating);

		HomeCommand =
			new AsyncCommand(
				() => SafeAsync(
					() =>
					{
						if (HasHome)
						{
							GoHome();

							return Task.CompletedTask;
						}

						return SetHomeAsync();
					}),
				() => !IsLocating);

		Bookmark = new RouteBookmark(_store,
			() => CanSearch ? new RoutePair(From!, To!, StopoversNow()) : null,
			TellAsync);

		UseLineCommand =
			new AsyncCommand<RouteLine>(line => SafeAsync(() => UseRouteAsync(line.Route)));

		ForgetLineCommand =
			new AsyncCommand<RouteLine>(
				line => SafeAsync(
					async () =>
					{
						if (line.Saved is not { } saved)
						{
							_store.RemoveRecentRoute(line.Route);
						}
						else if (Confirm is not { } confirm || await confirm(_localization.CurrentStrings.Plan.ForgetSavedRoute, line.Text))
						{
							_store.RemoveSavedRoute(saved);
						}
					}));

		SetNow();

		if (_settings.DefaultArrival)
		{
			IsArrival = true;
		}

		RefreshPlaces();
	}

	public Func<bool, Task>? OpenPlaceSearch { get; set; }

	public Func<JourneyQuery, Task>? OpenResults { get; set; }

	public Func<string, Task>? ShowError { get; set; }

	/// <summary>Asks before a saved route goes (title, what it is about).</summary>
	public Func<string, string, Task<bool>>? Confirm { get; set; }

	/// <summary>Opens the place search for a stopover; the answer comes back through <see cref="ViaPicked"/>.</summary>
	public Func<Task>? OpenViaSearch { get; set; }

	/// <summary>Asks for one of several answers (title, options); null when nothing was chosen.</summary>
	public Func<string, string, string[], Task<string?>>? Choose { get; set; }

	/// <summary>Opens the place search for the home place; the answer comes back through <see cref="SetHome"/>.</summary>
	public Func<Task>? OpenHomeSearch { get; set; }

	public AsyncCommand PickFromCommand { get; }

	public AsyncCommand PickToCommand { get; }

	public Command ToggleFromFavouriteCommand { get; }

	public Command ToggleToFavouriteCommand { get; }

	public Command SwapCommand { get; }

	public AsyncCommand AddViaCommand { get; }

	public AsyncCommand<StopoverRow> EditViaCommand { get; }

	public AsyncCommand<StopoverRow> StayCommand { get; }

	public Command<StopoverRow> MoveViaUpCommand { get; }

	public Command<StopoverRow> RemoveViaCommand { get; }

	public Command DepartCommand { get; }

	public Command ArriveCommand { get; }

	public Command NowCommand { get; }

	public Command<string> NudgeCommand { get; }

	public AsyncCommand SearchCommand { get; }

	/// <summary>Opens the search options (they are part of a search, so they are one tap from the planner).</summary>
	public AsyncCommand OpenRoutingCommand => field ??= new(() => Panes.GoToAsync(Routes.Routing, [], this));

	public Command ClearRoutesCommand { get; }

	public Command ToggleRoutesCommand { get; }

	public AsyncCommand UseLocationFromCommand { get; }

	public AsyncCommand UseLocationToCommand { get; }

	public AsyncCommand SetHomeCommand { get; }

	/// <summary>A place of the chip strip fills the next free field.</summary>
	public Command<Location> UsePlaceCommand { get; }

	/// <summary>The home row: goes home when home is set, otherwise sets it to the stop nearest to the passenger.</summary>
	public AsyncCommand HomeCommand { get; }

	/// <summary>Saves (and removes) the connection shown; the icon reflects whether it is saved.</summary>
	public RouteBookmark Bookmark { get; }

	public AsyncCommand<RouteLine> UseLineCommand { get; }

	public AsyncCommand<RouteLine> ForgetLineCommand { get; }

	/// <summary>Home, favourites and recent places, one strip of chips.</summary>
	public ObservableCollection<PlaceChip> PlaceChips { get; } = [];

	/// <summary>Saved routes, then the latest searches (all of them when expanded).</summary>
	public ObservableCollection<RouteLine> RouteLines { get; } = [];

	public bool HasRouteLines => RouteLines.Count > 0;

	public Command ClearRecentsCommand { get; }

	public Location? From
	{
		get;
		set
		{
			if (SetProperty(ref field, value))
			{
				Notify(nameof(FromName), nameof(FromPlace), nameof(NoFrom), nameof(FromStar));
				ToggleFromFavouriteCommand.ChangeCanExecute();

				OnRouteChanged();
			}
		}
	}

	/// <summary>The places to stop at on the way, in travel order.</summary>
	public ObservableCollection<StopoverRow> Stopovers { get; } = [];

	/// <summary>The "add a stopover" row: room for one more, and not in simple mode.</summary>
	public bool ShowAddVia => Stopovers.Count < Stopover.Most && SimpleMode.Current.Off;

	/// <summary>From two stopovers on, no provider plans the journey in one piece: the planner says how it is found.</summary>
	public bool ShowViaHint => Stopovers.Count > 1;

	private void OnSimpleModeChanged(object? sender, EventArgs e) => OnPropertyChanged(nameof(ShowAddVia));

	/// <summary>The stays offered, in minutes; the first one means none.</summary>
	private static readonly int[] Stays = [1, 5, 10, 15, 20, 30, 45, 60, 90, 120, 180, 240];

	/// <summary>The stopover the open place search is for; null for a new one.</summary>
	private StopoverRow? _pickingVia;

	private Task PickViaAsync(StopoverRow? row)
	{
		_pickingVia = row;

		return OpenViaSearch is { } open ? open() : Task.CompletedTask;
	}

	/// <summary>The answer of the place search for a stopover.</summary>
	public void ViaPicked(Location place)
	{
		if (_pickingVia is { } row)
		{
			row.Place = place;
		}
		else if (Stopovers.Count < Stopover.Most)
		{
			Stopovers.Add(new StopoverRow(this, place, 1));
		}

		OnStopoversChanged();
	}

	private async Task ChooseStayAsync(StopoverRow row)
	{
		if (Choose is not { } choose) return;

		PlanStrings strings = _localization.CurrentStrings.Plan;

		string[] options = [.. Stays.Select(minutes => minutes > 1 ? StopoverText.Length(minutes) : strings.StayNone)];

		if (Array.IndexOf(options, await choose(strings.Stay, row.Name, options)) is >= 0 and int chosen)
		{
			row.Minutes = Stays[chosen];
			OnStopoversChanged();
		}
	}

	private Stopover[] StopoversNow() => [.. Stopovers.Select(row => new Stopover(row.Place, row.Minutes))];

	private void SetStopovers(IEnumerable<Stopover> stops)
	{
		Stopovers.Clear();

		foreach (Stopover stop in stops.Take(Stopover.Most))
		{
			Stopovers.Add(new StopoverRow(this, stop.Place, stop.Minutes));
		}

		OnStopoversChanged();
	}

	private void OnStopoversChanged()
	{
		for (int i = 0; i < Stopovers.Count; i++)
		{
			Stopovers[i].CanMoveUp = i > 0;
		}

		Notify(nameof(ShowAddVia), nameof(ShowViaHint));

		OnRouteChanged();
	}

	/// <summary>The selected provider publishes route changes.</summary>
	public bool HasDisruptions => _providers.Supports(ProviderCapabilities.Disruptions);

	public Location? To
	{
		get;
		set
		{
			if (SetProperty(ref field, value))
			{
				Notify(nameof(ToName), nameof(ToPlace), nameof(NoTo), nameof(ToStar));
				ToggleToFavouriteCommand.ChangeCanExecute();

				OnRouteChanged();
			}
		}
	}

	/// <summary>Name line of the start; the placeholder when nothing is chosen yet.</summary>
	public string FromName => From?.Name ?? _localization.CurrentStrings.Plan.ChooseStart;

	/// <summary>City of the start, shown under the name.</summary>
	public string? FromPlace => From is null ? null : StopLabel.PlaceFor(From.Name, From.Place);

	public string ToName => To?.Name ?? _localization.CurrentStrings.Plan.ChooseDestination;

	public string? ToPlace => To is null ? null : StopLabel.PlaceFor(To.Name, To.Place);

	public bool HasRecentRoutes => Searched.Count > 0;

	/// <summary>The latest searches without the saved ones: those stand above them already.</summary>
	private List<RoutePair> Searched => [.. _store.RecentRoutes.Where(route => _store.FindSavedRoute(route) is null)];

	/// <summary>True while the list is cut short; the toggle then offers the rest.</summary>
	public bool CanExpandRoutes { get; private set => SetProperty(ref field, value); }

	public bool ShowAllRoutes
	{
		get;
		set
		{
			if (SetProperty(ref field, value))
			{
				RefreshRoutes();
			}
		}
	}

	public string RoutesToggleText =>
		ShowAllRoutes
			? _localization.CurrentStrings.Plan.ShowFewer
			: string.Format(CultureInfo.CurrentCulture, _localization.CurrentStrings.Plan.ShowAllSearches,
				Searched.Count);

	public bool NoFrom => From is null;

	public bool NoTo => To is null;

	public IconGlyph FromStar => Star(From);

	public IconGlyph ToStar => Star(To);

	public DateTime Date
	{
		get => _when.Date;
		set
		{
			if (!_syncing)
			{
				SetWhen(value.Date + _when.TimeOfDay, fromTimeOfDay: false);
			}
		}
	}

	public TimeSpan Time
	{
		get => _when.TimeOfDay;
		set
		{
			if (!_syncing)
			{
				SetWhen(_when.Date + TimeSpan.FromMinutes(Math.Floor(value.TotalMinutes)),
					fromTimeOfDay: true);
			}
		}
	}

	public DateTime MinDate { get; private set => SetProperty(ref field, value); } = Format.NowLocal().Date;

	public DateTime MaxDate => MinDate.AddYears(1);

	public string WhenText =>
		IsNow ? _localization.CurrentStrings.Departures.Now : $"{Format.DayLabel(_when)} \u00B7 " +
			  $"{_when.ToString(
				  "HH:mm",
				  CultureInfo.CurrentCulture)}";

	public bool IsArrival
	{
		get;
		set
		{
			if (SetProperty(ref field, value))
			{
				if (value && IsNow)
				{
					IsNow = false;
					GuessArrival();
				}
				else if (!value && _guess == _when)
				{
					// Nobody chose that time: departures are asked for from now on again.
					SetNow();
				}

				Notify(nameof(WhenText), nameof(IsDeparture));
			}
		}
	}

	/// <summary>The arrival time that stands in until one is chosen.</summary>
	private DateTime? _guess;

	/// <summary>"Arrive by now" means nothing: about an hour ahead, on a full quarter.</summary>
	private void GuessArrival()
	{
		DateTime at = Format.NowLocal().AddMinutes(60);

		_guess = at = at.AddMinutes((15 - at.Minute % 15) % 15);
		Apply(at);
	}

	/// <summary>Inverse of <see cref="IsArrival"/>, for the "Leave" toggle.</summary>
	public bool IsDeparture => !IsArrival;

	public bool IsNow
	{
		get;
		private set => SetProperty(ref field, value, [nameof(IsNotNow), nameof(WhenText)]);
	}

	public bool IsNotNow => !IsNow;

	public bool HasFavourites => _store.Favourites.Count > 0;

	public bool HasRecents => _store.Recents.Count > 0;

	public bool HasSavedRoutes => _store.SavedRoutes.Count > 0;

	public bool HasHome => _store.Home is not null;

	public string HomeName => _store.Home?.Name ?? _localization.CurrentStrings.Extras.HomeNotSet;

	/// <summary>True while the device position is being looked up.</summary>
	public bool IsLocating
	{
		get;
		private set
		{
			if (SetProperty(ref field, value))
			{
				UseLocationFromCommand.RaiseCanExecuteChanged();
				UseLocationToCommand.RaiseCanExecuteChanged();
				SetHomeCommand.RaiseCanExecuteChanged();
				HomeCommand.RaiseCanExecuteChanged();
			}
		}
	}

	public bool IsPlacesEmpty => !HasFavourites && !HasRecents && !HasRecentRoutes && !HasSavedRoutes;

	/// <summary>Two places; the same one twice only with a stopover elsewhere (there and back).</summary>
	public bool CanSearch =>
		From is { } from && To is { } to && (!SamePlace(from, to) || Stopovers.Any(row => !SamePlace(row.Place, from)));

	/// <summary>
	/// The badge on the disruptions icon: how many watched lines are affected. Fed by
	/// <see cref="WatchedLineStatus"/>: a fresh check when the last answer is older than its quiet period, then whatever the session already knows.
	/// </summary>
	private async Task RefreshWatchedBannerAsync()
	{
		try
		{
			await WatchedLineStatus.RefreshAsync(_network, _providers.SelectedId);
		}
		catch (Exception ex) { DiagnosticLog.Write($"Checking the watched lines failed: {ex.Message}"); }

		UpdateWatchedBanner();
	}

	/// <summary>Recomputes the badge from what the session knows (no fetch; called after every check).</summary>
	private void UpdateWatchedBanner()
	{
		int affected = _providers.Supports(ProviderCapabilities.Disruptions)
			? WatchedLineStatus.AffectedOf(_providers.SelectedId).Count
			: 0;

		DisruptionBadge = affected > 0 ? affected.ToString(CultureInfo.CurrentCulture) : string.Empty;
	}

	public void Refresh()
	{
		Safe(
			() =>
			{
				DateTime now = Format.NowLocal();

				// Stop ids belong to one provider: a switch invalidates start and destination.
				if (!string.Equals(_providerId, _providers.SelectedId, StringComparison.OrdinalIgnoreCase))
				{
					_providerId = _providers.SelectedId;
					From = null;
					To = null;
					SetStopovers([]);
					Notify(nameof(IsTrackingAvailable), nameof(HasDisruptions));
				}

				// The disruptions badge follows the provider switch (B4).
				_ = RefreshWatchedBannerAsync();

				// A chosen time in the past is a deliberate choice and stays; only a date the
				// picker can no longer show (before today) falls back to now.
				if (IsNow)
				{
					SetNow();
				}
				else if (_when.Date < now.Date)
				{
					if (IsArrival) GuessArrival();
					else Apply(now);
				}

				FollowDay(now);
			});
	}

	private void UsePlace(Location place)
	{
		if (From is null)
		{
			From = place;
		}
		else
		{
			To = place;
		}
	}

	/// <summary>
	/// Fills the planner from an external request (see the contract). Only what the caller gave is
	/// changed; the rest keeps what the user had. The time was validated by the resolver.
	/// </summary>
	public void ApplyContract(ResolvedPlan plan)
	{
		Safe(
			() =>
			{
				if (plan.From is { } from)
				{
					From = from;
				}

				if (plan.To is { } to)
				{
					To = to;
				}

				// A request that names its destination is a journey of its own: stopovers of an earlier one do not belong to it.
				if (plan.Stopovers is { Count: > 0 } stops)
				{
					SetStopovers(stops.Take(Stopover.Most));
				}
				else if (plan.Via is { } via)
				{
					SetStopovers((List<Stopover>)[new Stopover(via)]);
				}
				else if (plan.To is not null)
				{
					SetStopovers([]);
				}

				if (plan.Mode is { } mode)
				{
					IsArrival = mode == JourneySearchMode.Arrival;
				}

				if (plan.IsNow && !IsArrival)
				{
					SetNow();
				}
				else if (plan.IsNow)
				{
					IsNow = false;
					GuessArrival();
				}
				else if (plan.When is { } when)
				{
					IsNow = false;
					Apply(when);
				}
			});
	}

	private void SetWhen(DateTime candidate, bool fromTimeOfDay)
	{
		DateTime now = Format.NowLocal();

		// Convenience for the most common case only: on today's date, setting just the time to
		// one already gone means "the next time it is that time", i.e. tomorrow. Setting the date
		// (also back to today afterwards) is taken literally, so past times can be searched.
		if (fromTimeOfDay
			&& _when.Date == now.Date
			&& candidate.Date == now.Date
			&& now - candidate > RolloverGrace)
		{
			candidate = candidate.AddDays(1);
		}

		IsNow = false;

		Apply(candidate);
	}

	private void Nudge(string? minutes)
	{
		if (!int.TryParse(minutes, NumberStyles.Integer, CultureInfo.InvariantCulture, out int delta)) return;

		DateTime basis = IsNow ? Format.NowLocal() : _when;

		DateTime now = Format.NowLocal();

		DateTime next = basis.AddMinutes(delta);

		IsNow = false;

		// Not before today: the date picker could not show it.
		Apply(next.Date < now.Date ? now : next);
	}

	/// <summary>
	/// Called every few seconds while the planner is shown: "now" follows the clock, and a chosen time
	/// follows it once the clock overtakes it. A time that was already past when it was chosen stays.
	/// </summary>
	public void FollowClock()
	{
		DateTime now = Format.NowLocal();

		DateTime minute = Minute(now);

		DateTime seen = _clockSeen;

		_clockSeen = minute;

		if (_when < minute && (IsNow || _when >= seen))
		{
			if (_guess == _when) GuessArrival();
			else Apply(now);
		}

		// Only once the time itself is of today.
		if (_when.Date >= now.Date) FollowDay(now);
	}

	/// <summary>
	/// The first day to choose moves on at midnight. After the time: raising the minimum first makes the native picker pull
	/// an older date up by itself, and that arrives here as a date the passenger chose ("now" was lost over midnight).
	/// </summary>
	private void FollowDay(DateTime now)
	{
		if (MinDate == now.Date) return;

		MinDate = now.Date;
		OnPropertyChanged(nameof(MaxDate));
	}

	private static DateTime Minute(DateTime value) =>
		new(value.Year, value.Month, value.Day, value.Hour, value.Minute, 0, value.Kind);

	private void SetNow()
	{
		Apply(Format.NowLocal());

		IsArrival = false;
		IsNow = true;
	}

	private void Apply(DateTime value)
	{
		_syncing = true;

		try
		{
			_when = new DateTime(value.Year, value.Month, value.Day, value.Hour, value.Minute, 0,
				DateTimeKind.Unspecified);

			Notify(nameof(Date), nameof(Time), nameof(WhenText));
		}
		finally
		{
			_syncing = false;
		}
	}

	private async Task PickAsync(bool isFrom)
	{
		if (OpenPlaceSearch is not null)
		{
			await OpenPlaceSearch(isFrom);
		}
	}

	private async Task SearchAsync()
	{
		if (!CanSearch || OpenResults is null) return;

		if (!TryBuildQuery(out JourneyQuery query)) return;

		await OpenResults(query);

		// Behind the navigation: the planner's lists follow at once on this thread, and the results waited for them.
		_store.AddRecentRoute(new RoutePair(query.From, query.To, query.Stopovers));
	}

	private bool TryBuildQuery(out JourneyQuery query)
	{
		query = default!;

		if (From is null || To is null) return false;

		DateTime now = Format.NowLocal();
		DateTime target = IsNow ? now : _when;

		query = new JourneyQuery
		{
			From = From,
			To = To,
			Stopovers = StopoversNow(),
			DateTime = IsNow ? Format.Now() : Format.ToOffset(target),
			IsNow = IsNow,
			SearchMode = IsArrival ? JourneySearchMode.Arrival : JourneySearchMode.Departure,
			MaxResults = _settings.MaxResults,
			TimeoutSeconds = _settings.TimeoutSeconds,
			Routing = _settings.Routing
		};

		return true;
	}

	/// <summary>The way back: the stopovers turn round too.</summary>
	private void Swap()
	{
		(From, To) = (To, From);

		if (Stopovers.Count > 1)
		{
			SetStopovers(Enumerable.Reverse(StopoversNow()));
		}
	}

	private void ToggleFavourite(Location? place)
	{
		if (place is not null)
		{
			_store.SetFavourite(place, !_store.IsFavourite(place));
		}
	}

	/// <summary>No star without a place; the button keeps its room.</summary>
	private IconGlyph Star(Location? place) =>
		place is null ? IconGlyph.None : _store.IsFavourite(place) ? IconGlyph.StarFilled : IconGlyph.Star;

	private void OnRouteChanged()
	{
		SearchCommand.RaiseCanExecuteChanged();

		OnPropertyChanged(nameof(CanSearch));

		Bookmark.Refresh();
	}

	private void OnStoreChanged(object? sender, EventArgs e) => OnUi(RefreshPlaces);

	/// <summary>Rebuilds the list of searched connections, honouring the "show all" toggle.</summary>
	private void RefreshRoutes()
	{
		List<RoutePair> all = Searched;

		IEnumerable<RoutePair> shown = ShowAllRoutes ? all : all.Take(CollapsedRoutes);

		// In place, like the chips: a new search builds one row, not the whole card. The store hands out the same
		// objects while nothing about them changed.
		CollectionSync.Merge(
			RouteLines,
			(List<RouteLine>)
			[
				.. _store.SavedRoutes.Select(saved =>
					new RouteLine(new(saved.From, saved.To, saved.Stopovers), saved) { Owner = this }),
				.. shown.Select(route => new RouteLine(route, null) { Owner = this })
			],
			static (line, next) => ReferenceEquals(line.Saved, next.Saved)
				&& (next.Saved is not null || ReferenceEquals(line.Route, next.Route)));

		CanExpandRoutes = all.Count > CollapsedRoutes;

		if (!CanExpandRoutes && ShowAllRoutes)
		{
			// The list shrank below the fold: fold it back without recursing.
			ShowAllRoutes = false;
		}

		Notify(nameof(HasRecentRoutes), nameof(HasRouteLines), nameof(RoutesToggleText));
	}

	private async Task UseRouteAsync(RoutePair route)
	{
		From = route.From;
		To = route.To;
		SetStopovers(route.Stopovers);

		if (CanSearch)
		{
			await SearchAsync();
		}
	}

	private Task TellAsync(string message) => ShowError is { } show ? show(message) : Task.CompletedTask;

	private void RefreshPlaces()
	{
		Safe(
			() =>
			{
				RefreshRoutes();

				IReadOnlyList<Location> favourites = _store.Favourites;

				CollectionSync.Merge(
					PlaceChips,
					(List<PlaceChip>)
					[
						.. favourites.Select(place => new PlaceChip(place, true) { UseCommand = UsePlaceCommand }),
						.. _store.Recents.Where(recent => !favourites.Any(favourite => SamePlace(favourite, recent)))
							.Select(place => new PlaceChip(place, false) { UseCommand = UsePlaceCommand })
					],
					static (chip, next) => chip.IsFavourite == next.IsFavourite && ReferenceEquals(chip.Place, next.Place));

				Notify(nameof(HasFavourites), nameof(HasSavedRoutes), nameof(HasHome), nameof(HomeName),
					nameof(HasRecents), nameof(IsPlacesEmpty), nameof(FromStar), nameof(ToStar));
			});
	}

	private void RefreshLocalizedProperties()
	{
		UpdateWatchedBanner();

		Notify(nameof(DisruptionsDescription), nameof(FromName), nameof(ToName),
			nameof(WhenText), nameof(RoutesToggleText), nameof(HomeName));
	}

	private static bool SamePlace(Location a, Location b) =>
		a.IsStation
			&& b.IsStation
			? string.Equals(a.StopKey, b.StopKey, StringComparison.OrdinalIgnoreCase)
			: a.Name == b.Name && a.Place == b.Place;

	private void Safe(Action action)
	{
		try
		{
			action();
		}
		catch (Exception ex)
		{
			Report(ex);
		}
	}

	private async Task SafeAsync(Func<Task> action)
	{
		try
		{
			await action();
		}
		catch (OperationCanceledException) { }
		catch (Exception ex)
		{
			Report(ex);
		}
	}

	private void Report(Exception ex)
	{
		DiagnosticLog.Write($"Plan error:\n{ex}");

		try
		{
			ShowError?.Invoke(UserError.Text(ex, _settings.ShowTechnicalDetails));
		}
		catch (Exception inner)
		{
			DiagnosticLog.Write($"Plan error reporting failed: {inner.Message}");
		}
	}
}