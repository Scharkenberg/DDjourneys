using DDjourneys.Core.Diagnostics;
using System.Collections.ObjectModel;
using System.Globalization;
using DDjourneys.Core.Models;
using DDjourneys.Core.Providers;
using DDjourneys.Core.Providers.Abstractions;
using DDjourneys.Core.Tracking;
using DDjourneys.Core.Services;
using DDjourneys.Localization;
using DDjourneys.Support;
using Location = DDjourneys.Core.Models.Location;

namespace DDjourneys.Pages;

public sealed partial class ResultsViewModel :
	DisposableViewModel,
	IQueryAttributable
{
	private enum StatusKind
	{
		None,
		NoConnections,
		JourneysCouldNotBeDisplayed,
		SearchServiceUnavailable,
		PlacesNotUsable
	}

	/// <summary>A search the provider did not answer; keeps the full result for the technical detail.</summary>
	private sealed class SearchFailedException(JourneyResult result) :
		Exception(
			string.IsNullOrWhiteSpace(result.ErrorDetail)
				? result.ErrorMessage
				: $"{result.ErrorMessage}: {result.ErrorDetail}")
	{
		public JourneyResult Result { get; } = result;
	}

	private readonly JourneyService _journeys;
	private readonly AppSettings _settings;
	private readonly LocalizationService _localization;
	private readonly IJourneyTracker _tracker;
	private readonly ProviderRegistry _providers;

	private JourneyQuery? _query;

	/// <summary>The search as it was handed over (<see cref="_query"/> moves on with "now").</summary>
	private JourneyQuery? _given;

	/// <summary>How many cards "Earlier" put before the asked time (on "arrive by": "Later" after it).</summary>
	private int _beyond;
	private CancellationTokenSource? _load;
	private CancellationTokenSource? _paging;
	private StatusKind _statusKind;
	private string? _statusDetail;

	/// <summary>The two places without a connection, when a journey with stopovers found none.</summary>
	private (Location From, Location To)? _gap;

	public ResultsViewModel(JourneyService journeys, AppSettings settings, PlaceStore places,
		IJourneyTracker tracker, ProviderRegistry providers)
	{
		_journeys = journeys;
		_settings = settings;
		_localization = LocalizationService.Current;
		_tracker = tracker;
		_providers = providers;

		Bookmark = new RouteBookmark(places, () => _query is { } asked ? new RoutePair(asked.From, asked.To, asked.Stopovers) : null,
			message => ShowError?.Invoke(message) ?? Task.CompletedTask, hideWhenUnavailable: true);

		ListenToLocalization(_localization, RefreshLanguage);

		// The line colours are baked into the chips, so a new colour set rebuilds them.
		Subscribe(() => ModeColorSet.Changed += OnModeColorSetChanged,
			() => ModeColorSet.Changed -= OnModeColorSetChanged);

		// The bell of every card follows the watchlist (followed here, on the journey page or stopped elsewhere).
		Subscribe(() => _tracker.WatchedChanged += OnWatchedChanged,
			() => _tracker.WatchedChanged -= OnWatchedChanged);

		// Simple mode switches the shape of every card on screen.
		Subscribe(() => SimpleMode.Changed += OnSimpleModeChanged,
			() => SimpleMode.Changed -= OnSimpleModeChanged);

		RefreshCommand = new Command(() => _ = LoadAsync(pulled: true));

		ReloadCommand = new Command(() => _ = LoadAsync(pulled: false));

		PreviousCommand =
			new AsyncCommand(LoadPreviousAsync, () => CanGoPrevious, onError: ReportContinuationFailure);

		NextCommand = new AsyncCommand(LoadNextAsync, () => CanGoNext, onError: ReportContinuationFailure);

		OpenJourneyCommand = new AsyncCommand<Journey>(OpenAsync, onError: ReportOpenFailure);

		Items.CollectionChanged +=
			(_, _) =>
			{
				OnPropertyChanged(nameof(ShowStatus));

				RefreshContinuationState();
			};
	}

	public Func<Journey, Task>? OpenJourney { get; set; }

	/// <summary>The search these results answer (handed on so a ride can ask for alternatives).</summary>
	public JourneyQuery? Query => _query;

	public Func<string, Task>? ShowError { get; set; }

	/// <summary>Saves (and removes) the searched connection; the icon shows whether it is saved.</summary>
	public RouteBookmark Bookmark { get; }

	public Command RefreshCommand { get; }

	public Command ReloadCommand { get; }

	public AsyncCommand PreviousCommand { get; }

	public AsyncCommand NextCommand { get; }

	public AsyncCommand<Journey> OpenJourneyCommand { get; }

	public ObservableCollection<JourneyCardModel> Items { get; } = [];

	/// <summary>Start and destination, split so the header can put the city under the name.</summary>
	public string FromName { get; private set => SetProperty(ref field, value); } = string.Empty;

	public string? FromPlace { get; private set => SetProperty(ref field, value); }

	public string ToName { get; private set => SetProperty(ref field, value); } = string.Empty;

	public string? ToPlace { get; private set => SetProperty(ref field, value); }

	public string WhenText { get; private set => SetProperty(ref field, value); } = string.Empty;

	/// <summary>The stopovers, and that the journeys are put together from several searches.</summary>
	public string? ViaText { get; private set => SetProperty(ref field, value); }

	public string StatusText { get; private set => SetProperty(ref field, value); } = string.Empty;

	public bool IsRefreshing { get; set => SetProperty(ref field, value); }

	public bool IsLoading
	{
		get;
		private set
		{
			if (SetProperty(ref field, value))
			{
				RefreshContinuationState();
			}
		}
	}

	public bool IsPaging
	{
		get;
		private set
		{
			if (field == value) return;

			field = value;

			OnPropertyChanged();

			RefreshContinuationState();
		}
	}

	public bool HasError { get; private set => SetProperty(ref field, value); }

	public bool ShowStatus => Items.Count == 0;

	// Paging moves a time window with ordinary searches, so it needs no provider session.
	public bool CanGoPrevious => !IsPaging && !IsLoading && Items.Count > 0;

	public bool CanGoNext => !IsPaging && !IsLoading && Items.Count > 0;

	/// <summary>"Later" stands (switched off) while something is asked for: without it the end of the list would jump.</summary>
	public bool ShowsNext => Items.Count > 0;

	public void ApplyQueryAttributes(IDictionary<string, object> query)
	{
		if (query.TryGetValue(
				Routes.Query,
				out object? value)
			&& value is JourneyQuery journeyQuery
			&& !ReferenceEquals(_given, journeyQuery))
		{
			_given = _query = journeyQuery;

			Bookmark.Refresh();

			FromName = journeyQuery.From.Name;

			FromPlace = StopLabel.PlaceFor(journeyQuery.From.Name, journeyQuery.From.Place);

			ToName = journeyQuery.To.Name;

			ToPlace = StopLabel.PlaceFor(journeyQuery.To.Name, journeyQuery.To.Place);

			WhenText = DescribeWhen(journeyQuery);

			ViaText = StopoverText.Header(journeyQuery);

			_ = LoadAsync(pulled: false);
		}
	}

	protected override void OnDisposing() => Cancel();

	public void Cancel()
	{
		_load?.Cancel();
		_load = null;
		_paging?.Cancel();
		_paging = null;

		IsLoading = false;
		IsRefreshing = false;
		IsPaging = false;
	}

	private async Task LoadAsync(bool pulled)
	{
		JourneyQuery? query = _query;

		if (query is null)
		{
			// The pull set the control's own state; it follows ours back.
			IsRefreshing = false;

			return;
		}

		// A new search (or a pull) outranks a page that is still being fetched: dropped, it left the pull's
		// spinner on for good and a new query unanswered.
		_paging?.Cancel();
		_paging = null;
		IsPaging = false;
		_load?.Cancel();

		var cts = _load = new CancellationTokenSource();

		// The same search asked again keeps its cards until the answer is in; a new one starts empty.
		if (!ReferenceEquals(_shown, _given))
		{
			Items.Clear();
			_beyond = 0;
		}
		else if (query.IsNow)
		{
			_query = query = query with { DateTime = Format.Now() };
			if (!_showingKept) WhenText = DescribeWhen(query);
		}

		_shown = _given;
		HasError = false;

		SetStatus(StatusKind.None);

		IsLoading = true;
		IsRefreshing = pulled;

		bool toppingUp = false;

		// What was added with "Earlier" and "Later" is asked for again, on each side as far as one search goes.
		JourneyQuery asked = query with
		{
			MaxResults = Math.Max(query.MaxResults, Math.Min(Items.Count - _beyond, AppSettings.MaxResultsLimit))
		};

		try
		{
			// The first answer is shown at once; what is missing up to the wanted count follows below.
			JourneyResult result = await _journeys.SearchFirstAsync(asked, cts.Token);

			if (cts.IsCancellationRequested) return;

			if (!result.IsSuccessful)
			{
				DiagnosticLog.Write($"Journey search not answered: {result.Outcome} {result.ErrorMessage} {result.ErrorDetail}");

				if (KeepsCards()) return;

				HasError = true;

				// "Not suitable" is about the chosen places, not about the service: choosing them again
				// helps, trying again does not.
				if (result.Outcome == JourneyOutcome.NotSuitable)
				{
					SetStatus(StatusKind.PlacesNotUsable, result.ErrorMessage);
				}
				else if (!ShowKept(query))
				{
					SetStatus(StatusKind.SearchServiceUnavailable, result.ErrorDetail);
				}

				return;
			}

			// The searched place may come without a city; the journeys know which one it is in.
			if (result.Journeys.Count > 0)
			{
				FromPlace ??= StopLabel.PlaceFor(FromName, result.Journeys[0].Origin?.Place);

				ToPlace ??= StopLabel.PlaceFor(ToName, result.Journeys[0].Destination?.Place);
			}

			LeaveKept(query);

			List<JourneyCardModel> cards = CardsOf(result.Journeys);
			bool lacking = cards.Count > 0 && (cards.Count < asked.MaxResults || _beyond > 0);

			// Asked again, a short first answer only renews the cards it knows: the list does not shrink until the rest is in.
			if (lacking && Items.Count > cards.Count) Renew(cards);
			else CollectionSync.Show(Items, cards);

			if (Items.Count == 0)
			{
				HasError = result.Journeys.Count > 0;
				_gap = result.Gap;

				SetStatus(HasError ? StatusKind.JourneysCouldNotBeDisplayed : StatusKind.NoConnections);
			}
			else if (lacking)
			{
				toppingUp = true;

				await TopUpAsync(asked, cards, cts);
			}
		}
		catch (OperationCanceledException) { }
		catch (Exception ex)
		{
			DiagnosticLog.Write($"Journey search failed:\n{ex}");

			if (!cts.IsCancellationRequested && !KeepsCards() && !ShowKept(query))
			{
				HasError = true;

				SetStatus(StatusKind.SearchServiceUnavailable);
			}
		}
		finally
		{
			if (ReferenceEquals(_load, cts))
			{
				IsLoading = false;
				IsRefreshing = false;
				_load = null;

				if (!_showingKept && !HasError && Items.Count > 0)
				{
					Kept.Keep(KeyOf(query), [.. Items.Select(item => item.Journey)]);
				}

				if (toppingUp)
				{
					IsPaging = false;
				}

				RefreshContinuationState();
			}

			cts.Dispose();
		}
	}

	/// <summary>A fresh answer takes the place of kept journeys: the header says the asked time again.</summary>
	private void LeaveKept(JourneyQuery query)
	{
		if (!_showingKept) return;

		_showingKept = false;
		WhenText = DescribeWhen(query);
	}

	/// <summary>A search repeated in vain leaves its cards where they are and only says so.</summary>
	private bool KeepsCards()
	{
		if (Items.Count == 0) return false;

		ShowError?.Invoke(_localization.CurrentStrings.Common.CouldNotReachService);

		return true;
	}

	/// <summary>The page's clock: journeys that have left step back.</summary>
	public void Tick()
	{
		foreach (JourneyCardModel card in Items) card.Tick();
	}

	/// <summary>A card per journey; one that cannot be shown is left out and logged.</summary>
	private List<JourneyCardModel> CardsOf(IReadOnlyList<Journey> journeys)
	{
		List<JourneyCardModel> cards = [with(capacity: journeys.Count)];

		foreach (Journey journey in journeys)
		{
			try
			{
				var card = new JourneyCardModel(journey) { Passenger = _settings.Passenger, Actions = FollowActions(journey) };

				card.HeadedBy(FromName, FromPlace, ToName, ToPlace);
				card.Tick();
				card.IsOpen = IsOpened(journey);
				cards.Add(card);
			}
			catch (Exception ex) { DiagnosticLog.Write($"Journey card failed:\n{ex}"); }
		}

		return cards;
	}

	/// <summary>
	/// Adds what the first answer lacked up to the wanted count, while the cards already stand: the page is
	/// readable after one round trip instead of after every top-up search. The paging spinner shows meanwhile
	/// and earlier/later wait for it (a page asked now would race the list). Later journeys go to the end,
	/// earlier ones ("arrive by") to the front. <paramref name="first"/> is the first answer; where more cards still stand
	/// (a repeated search) the list becomes the whole answer now, with what had been added on the other side of the asked time.
	/// </summary>
	private async Task TopUpAsync(JourneyQuery query, List<JourneyCardModel> first, CancellationTokenSource cts)
	{
		bool renewing = _beyond > 0 || Items.Count > first.Count;

		IsLoading = false;
		IsRefreshing = false;
		IsPaging = true;

		bool front = query.SearchMode == JourneySearchMode.Arrival;
		var shown = (Journey[])[.. first.Select(item => item.Journey)];
		IReadOnlyList<Journey> more = [];
		IReadOnlyList<Journey> beyond = [];

		try
		{
			more = await _journeys.TopUpAsync(query, shown, cts.Token);

			if (_beyond > 0)
			{
				JourneyResult other =
					await _journeys.PageAsync(query, shown, !front, Math.Min(_beyond, AppSettings.MaxResultsLimit), cts.Token);

				// Not answered: what stands there stays.
				if (!other.IsSuccessful) return;

				beyond = other.Journeys;
			}
		}
		catch (Exception ex) when (ex is not OperationCanceledException)
		{
			DiagnosticLog.Write($"Journey top-up failed: {ex.Message}");

			return;
		}

		if (cts.IsCancellationRequested) return;

		if (renewing)
		{
			List<JourneyCardModel> others = CardsOf(beyond);

			first.InsertRange(front ? 0 : first.Count, CardsOf(more));
			first.InsertRange(front ? first.Count : 0, others);
			_beyond = others.Count;
			CollectionSync.Show(Items, first);
		}
		else
		{
			int at = front ? 0 : Items.Count;

			foreach (JourneyCardModel card in CardsOf(more)) Items.Insert(at++, card);
		}

		DiagnosticLog.Write($"[Results] topped up by {more.Count} after the first answer");
	}

	/// <summary>The cards of the journeys that are in the answer take their new state, the others stay as they are.</summary>
	private void Renew(List<JourneyCardModel> cards)
	{
		for (int i = 0; i < Items.Count; i++)
		{
			string id = JourneyWindow.IdentityOf(Items[i].Journey);

			if (cards.Find(card => JourneyWindow.IdentityOf(card.Journey) == id) is { } renewed) Items[i] = renewed;
		}
	}

	private Task LoadPreviousAsync() => LoadAdjacentAsync(previous: true);

	private Task LoadNextAsync() => LoadAdjacentAsync(previous: false);

	private async Task LoadAdjacentAsync(bool previous)
	{
		JourneyQuery? query = _query;

		if (query is null || Items.Count == 0 || IsPaging) return;

		Journey[] shown = [.. Items.Select(item => item.Journey)];

		var cts = _paging = new CancellationTokenSource();

		IsPaging = true;

		HasError = false;

		try
		{
			JourneyResult result =
				await _journeys.PageAsync(query, shown, previous, QueryMaxResults(), cts.Token);

			if (cts.IsCancellationRequested) return;

			if (!result.IsSuccessful) throw new SearchFailedException(result);

			List<JourneyCardModel> more = CardsOf(result.Journeys);

			if (more.Count == 0)
			{
				ShowError?.Invoke(_localization.CurrentStrings.Results.NoConnections);

				return;
			}

			// The service is back: kept journeys make room for fresh ones.
			if (_showingKept)
			{
				LeaveKept(query);
				Items.Clear();
				_beyond = 0;
			}

			// Added at their end of the list: what is on screen stays.
			int at = previous ? 0 : Items.Count;

			foreach (JourneyCardModel card in more) Items.Insert(at++, card);

			if (previous == (query.SearchMode == JourneySearchMode.Departure)) _beyond += more.Count;
		}
		finally
		{
			if (ReferenceEquals(_paging, cts))
			{
				_paging = null;
				IsPaging = false;
			}

			cts.Dispose();
		}
	}

	private int QueryMaxResults()
	{
		return Math.Clamp(_query?.MaxResults ?? 5, 1, 10);
	}

	private void RefreshContinuationState()
	{
		Notify(nameof(CanGoPrevious), nameof(CanGoNext), nameof(ShowsNext));

		PreviousCommand.RaiseCanExecuteChanged();

		NextCommand.RaiseCanExecuteChanged();
	}

	private async Task OpenAsync(Journey journey)
	{
		if (OpenJourney is null) return;

		_opened = JourneyWindow.IdentityOf(journey);
		await OpenJourney(journey);
	}

	/// <summary>The journey opened last, and whether its page stands beside the list.</summary>
	private string? _opened;
	private bool _openedBeside;

	/// <summary>Marks the card whose journey is open beside the list, or none.</summary>
	public void MarkOpened(bool beside)
	{
		_openedBeside = beside;

		foreach (JourneyCardModel card in Items) card.IsOpen = IsOpened(card.Journey);
	}

	private bool IsOpened(Journey journey) => _openedBeside && JourneyWindow.IdentityOf(journey) == _opened;

	private void ReportOpenFailure(Exception ex)
	{
		ShowError?.Invoke(_localization.CurrentStrings.Common.CouldNotOpenJourney);
	}

	private void ReportContinuationFailure(Exception ex)
	{
		string text = _localization.CurrentStrings.Common.CouldNotReachService;

		if (_settings.ShowTechnicalDetails && ex is SearchFailedException { Result.ErrorDetail: { Length: > 0 } detail })
			text += $"\n{detail}";

		ShowError?.Invoke(text);
	}

	/// <summary>Simple mode switches the shape of every card on screen (each card builds the other shape once).</summary>
	private void OnSimpleModeChanged(object? sender, EventArgs e)
	{
		foreach (JourneyCardModel item in Items)
		{
			item.Simple = SimpleMode.Current.IsOn;
		}
	}

	/// <summary>The bell of a result card: follow or stop following without opening the journey.</summary>
	private JourneyActions? FollowActions(Journey journey)
	{
		if (!_tracker.IsAvailable || !_providers.Supports(ProviderCapabilities.Tracking)) return null;

		JourneyActions actions = null!;

		actions = new JourneyActions
		{
			FollowCommand =
				new AsyncCommand(
					() => ToggleFollowAsync(actions, journey),
					null,
					ex => ShowError?.Invoke(
						string.Format(CultureInfo.CurrentCulture,
							_localization.CurrentStrings.Tracking.FollowFailed,
							UserError.Text(ex, _settings.ShowTechnicalDetails)))),
			CanFollow = true
		};

		ShowFollowState(actions, journey);

		return actions;
	}

	/// <summary>The bell flips with the tap; the service's answer (or a failure) sets the truth afterwards.</summary>
	private async Task ToggleFollowAsync(JourneyActions actions, Journey journey)
	{
		bool follow = _tracker.Find(journey) is null;

		actions.IsFollowed = follow;

		try
		{
			await (follow ? JourneyFollowing.FollowAsync(_tracker, journey, _query) : JourneyFollowing.StopAsync(_tracker, journey));
		}
		finally
		{
			ShowFollowState(actions, journey);
		}
	}

	private void ShowFollowState(JourneyActions actions, Journey journey)
	{
		bool followed = _tracker.Find(journey) is not null;

		actions.IsFollowed = followed;
		actions.FollowDescription =
			followed
				? _localization.CurrentStrings.Tracking.StopFollowing
				: _localization.CurrentStrings.Journey.FollowJourney;
	}

	private void OnWatchedChanged(object? sender, EventArgs e) =>
		OnUi(() =>
		{
			foreach (JourneyCardModel card in Items)
			{
				if (card.Actions is { } actions)
				{
					ShowFollowState(actions, card.Journey);
				}
			}
		});

	private void OnModeColorSetChanged(object? sender, EventArgs e) => OnUi(RefreshLanguage);

	private void RefreshLanguage()
	{
		if (_query is not null)
		{
			WhenText = DescribeWhen(_query);
			ViaText = StopoverText.Header(_query);
		}

		foreach (JourneyCardModel item in Items)
		{
			item.RefreshLocalization();
		}

		RefreshStatusText();
	}

	// The journeys last shown for the last few routes (process lifetime): a search the service cannot answer (offline, down) shows
	// those still to come, stamped with when they were fetched, instead of an empty page.
	private static readonly Recent<Journey[]> Kept = new();

	private bool _showingKept;

	/// <summary>The search the cards on screen answer.</summary>
	private JourneyQuery? _shown;

	private static string KeyOf(JourneyQuery query) =>
		string.Join('|', query.From.ProviderId, query.From.Id ?? query.From.Name, query.To.Id ?? query.To.Name, query.SearchMode,
			string.Join(',', query.Stopovers.Select(stop => $"{stop.Place.Id ?? stop.Place.Name}:{stop.Minutes}")));

	private bool ShowKept(JourneyQuery query)
	{
		if (!Kept.TryGet(KeyOf(query), out DateTimeOffset fetched, out Journey[]? kept)) return false;

		DateTimeOffset now = DateTimeOffset.Now;
		// Only what still lies ahead and near the asked time (the key leaves the time out: a search for tomorrow must
		// not show tonight's journeys).
		bool Near(Journey journey) =>
			(query.SearchMode == JourneySearchMode.Arrival ? JourneyWindow.PlannedEnd(journey) : JourneyWindow.PlannedStart(journey))
				is { } at && at >= query.DateTime - TimeSpan.FromHours(query.SearchMode == JourneySearchMode.Arrival ? 2 : 0.1)
				&& at <= query.DateTime + TimeSpan.FromHours(query.SearchMode == JourneySearchMode.Arrival ? 0.1 : 2);

		Journey[] ahead = [.. kept.Where(journey => (JourneyWindow.PlannedEnd(journey) ?? now) > now && Near(journey))];

		if (ahead.Length == 0) return false;

		CollectionSync.Show(Items, CardsOf(ahead));

		_showingKept = true;
		HasError = false;
		WhenText = string.Format(CultureInfo.CurrentCulture, _localization.CurrentStrings.Departures.CachedBoard,
			Format.Stamp(fetched));

		DiagnosticLog.Write($"[Results] the service did not answer: {ahead.Length} journeys of {fetched:HH:mm} shown");

		return true;
	}

	private void SetStatus(StatusKind kind, string? detail = null)
	{
		_statusKind = kind;

		_statusDetail = detail;

		StatusText = GetStatusText(kind);
	}

	private void RefreshStatusText()
	{
		StatusText = GetStatusText(_statusKind);
	}

	private string GetStatusText(StatusKind kind)
	{
		string text =
			kind switch
			{
				StatusKind.NoConnections =>
					_gap is { } gap
						? string.Format(CultureInfo.CurrentCulture, _localization.CurrentStrings.Results.NoConnectionBetween,
							StopoverText.NameOf(gap.From), StopoverText.NameOf(gap.To))
						: _localization.CurrentStrings.Results.NoConnections,
				StatusKind.JourneysCouldNotBeDisplayed =>
					_localization.CurrentStrings.Results.JourneysCouldNotBeDisplayed,
				StatusKind.SearchServiceUnavailable =>
					_localization.CurrentStrings.Common.CouldNotReachService,
				StatusKind.PlacesNotUsable => _localization.CurrentStrings.Results.PlacesNotUsable,
				_ => string.Empty
			};

		// The technical cause (HTTP status, start of the answer) is for the technical-details mode.
		return text.Length > 0
			&& _settings.ShowTechnicalDetails
			&& !string.IsNullOrWhiteSpace(_statusDetail) ? $"{text}\n{_statusDetail}" : text;
	}

	private string DescribeWhen(JourneyQuery query)
	{
		DateTime wall = Format.ToWall(query.DateTime);

		string mode =
			query.SearchMode
				== JourneySearchMode.Arrival
				? _localization.CurrentStrings.Plan.Arrival
				: _localization.CurrentStrings.Plan.Departure;

		string day = Format.DayLabel(wall);

		return $"{day} \u00b7 {mode} {wall.ToString("HH:mm", CultureInfo.CurrentCulture)}";
	}
}