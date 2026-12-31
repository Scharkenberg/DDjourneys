using DDjourneys.Core.Diagnostics;
using System.Collections.ObjectModel;
using System.Globalization;
using DDjourneys.Core.Models;
using DDjourneys.Core.Providers;
using DDjourneys.Core.Services;
using DDjourneys.Localization;
using DDjourneys.Support;

namespace DDjourneys.Pages;

/// <summary>A line named by a route change.</summary>
public sealed record DisruptionLineRow(DisruptionLine Line)
{
	public string Name => Line.Name;

	public ChipLook Look => ModeChips.For(Line.Mode);
}

/// <summary>
/// One entry of the list: a route change or a general notice of the network. The list shows the title, the lines,
/// the period and a short excerpt; the full text opens on its own page, so nothing in the list changes height or
/// moves when an entry is tapped.
/// </summary>
public sealed partial class DisruptionRow : ObservableObject
{
	/// <summary>The page view model whose commands the row's buttons run (bound directly: no ancestor lookup per row).</summary>
	public DisruptionsViewModel? Owner { get; set; }

	private const int ExcerptLength = 160;

	private readonly Disruption? _change;

	public DisruptionRow(Disruption change)
	{
		_change = change;

		Id = change.Id;
		Title = change.Title;
		Description = change.Description;
		Html = HtmlOf(change.DescriptionHtml, change.Description);

		Lines = (List<DisruptionLineRow>)[.. change.Lines.Select(line => new DisruptionLineRow(line))];
		UnfoldCommand = new Command(() => IsUnfolded = !IsUnfolded);
	}

	public DisruptionRow(NetworkBanner banner)
	{
		Id = string.Empty;
		Title = banner.Title;
		Description = banner.Description;
		Html = HtmlOf(banner.DescriptionHtml, banner.Description);
		Lines = [];
		IsBanner = true;
	}

	public string Id { get; }

	public string Title { get; }

	/// <summary>Plain text of the description.</summary>
	public string Description { get; }

	/// <summary>The description as HTML for the detail page (the provider's markup, or the plain text in paragraphs).</summary>
	public string Html { get; }

	public bool IsBanner { get; }

	public IReadOnlyList<DisruptionLineRow> Lines { get; }

	public bool HasLines => Lines.Count > 0;

	private const int MostLines = 5;

	/// <summary>The lines on the card: one row, until the passenger unfolds the others.</summary>
	public IReadOnlyList<DisruptionLineRow> FirstLines => IsUnfolded || !HasMoreLines ? Lines : (List<DisruptionLineRow>)[.. Lines.Take(MostLines)];

	public bool HasMoreLines => Lines.Count > MostLines + 1;

	/// <summary>"+12": the lines the card leaves out.</summary>
	public string MoreLines => HasMoreLines && !IsUnfolded ? $"+{Lines.Count - MostLines}" : string.Empty;

	/// <summary>Every line is on the card; only until the page is left.</summary>
	public bool IsUnfolded { get; set => SetProperty(ref field, value, [nameof(FirstLines), nameof(MoreLines), nameof(Turn)]); }

	public double Turn => IsUnfolded ? 180 : 0;

	public Command? UnfoldCommand { get; }

	public bool AffectsRouting => _change?.AffectsRouting == true;

	public string KindText
	{
		get
		{
			DisruptionsStrings strings = LocalizationService.Current.CurrentStrings.Disruptions;

			return IsBanner ? strings.Notices : _change!.IsPlanned ? strings.Planned : strings.ShortTerm;
		}
	}

	/// <summary>First part of the description on one line, for the list.</summary>
	public string Excerpt => field ??= Shorten(Description);

	private static string Shorten(string description)
	{
		string text = string.Join(" ", description.Split(['\r', '\n', '\t', ' '], StringSplitOptions.RemoveEmptyEntries));

		if (text.Length <= ExcerptLength) return text;

		// Between two words, never inside one.
		int end = text.LastIndexOf(' ', ExcerptLength);

		return text[..(end > 0 ? end : ExcerptLength)].TrimEnd(' ', ',', ';', ':', '-', '–', '.') + "…";
	}

	public bool HasExcerpt => Excerpt.Length > 0;

	/// <summary>The validity period of now, else the next one, as "from – until".</summary>
	public string? PeriodText
	{
		get
		{
			DisruptionPeriod? period = _change?.PeriodAt(DateTimeOffset.UtcNow);

			if (period is null) return null;

			DisruptionsStrings strings = LocalizationService.Current.CurrentStrings.Disruptions;

			string? begin = Stamp(period.Begin);
			string? end = Stamp(period.End);

			return (begin, end) switch
			{
				(not null, not null) => string.Format(CultureInfo.CurrentCulture, strings.Range, begin, end),
				(not null, null) => string.Format(CultureInfo.CurrentCulture, strings.From, begin),
				(null, not null) => string.Format(CultureInfo.CurrentCulture, strings.Until, end),
				_ => null
			};
		}
	}

	public string KindAndPeriod => PeriodText is { } period ? $"{KindText}\u00a0· {period}" : KindText;

	public string Summary =>
		string.Join(", ", new[] { KindText, Title, PeriodText }.Where(part => !string.IsNullOrEmpty(part)));

	private static string HtmlOf(string html, string plain)
	{
		if (!string.IsNullOrWhiteSpace(html)) return html;

		return string.Concat(
			plain.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
				.Select(line => $"<p>{System.Net.WebUtility.HtmlEncode(line)}</p>"));
	}

	/// <summary>"Thu, Dec 31, 22:30", with the year when it is far away.</summary>
	private static string? Stamp(DateTimeOffset? value)
	{
		if (value is not { } moment) return null;

		DateTime wall = Format.ToWall(moment);
		string year = Math.Abs((wall - Format.NowLocal()).TotalDays) > 180 ? $" {wall.Year}" : string.Empty;

		return $"{Format.DayLabel(wall)}{year}, {Format.Time(moment)}";
	}
}

/// <summary>
/// Route changes of the network (rc): construction, detours and short-term disruptions, filterable by line
/// and, when opened from a departure, limited to the changes of that departure.
/// </summary>
public sealed partial class DisruptionsViewModel : StatusViewModel, IQueryAttributable
{
	private readonly NetworkService _network;
	private readonly LocalizationService _localization;
	private string _providerId;
	private IReadOnlyList<Disruption> _changes = [];
	private IReadOnlyList<NetworkBanner> _banners = [];
	private HashSet<string> _only = [with(StringComparer.Ordinal)];
	private CancellationTokenSource? _load;
	private CancellationTokenSource? _build;
	private bool _loaded;

	/// <summary>The row made for each change or banner of the current answer: filtering reuses them (merged in place).</summary>
	private readonly Dictionary<object, DisruptionRow> _rowOf = new(ReferenceEqualityComparer.Instance);

	public DisruptionsViewModel(NetworkService network, ProviderRegistry providers)
	{
		_network = network;
		_localization = LocalizationService.Current;
		_providerId = providers.SelectedId;

		// Messages and line ids belong to one provider: a switch drops them and loads the new provider's.
		Subscribe(() => providers.SelectionChanged += OnProviderChanged,
			() => providers.SelectionChanged -= OnProviderChanged);

		// The refresh control runs its command also when the page's own load switches it on: that load is no pull
		// (every opened stop, run and disruption list was asked for twice).
		RefreshCommand = new AsyncCommand(() =>
		{
			if (_loading) return Task.CompletedTask;

			_network.ForgetDisruptions();

			return LoadAsync();
		});

		ShowAllCommand =
			new Command(
				() =>
				{
					_only = [with(StringComparer.Ordinal)];
					OnPropertyChanged(nameof(IsLimited));
					_ = RebuildAsync();
				});

		OpenCommand = new AsyncCommand<DisruptionRow>(OpenAsync);

		// The cards hold words.
		ListenToLocalization(_localization, () =>
		{
			_rowOf.Clear();
			BuildYourLines();
			_ = RebuildAsync();
		});
	}

	public AsyncCommand RefreshCommand { get; }

	public Command ShowAllCommand { get; }

	/// <summary>Opens the full text of an entry on its own page.</summary>
	public AsyncCommand<DisruptionRow> OpenCommand { get; }

	public ObservableCollection<DisruptionRow> Rows { get; } = [];

	/// <summary>The watched lines' own active disruptions, pinned above the list. Their state feeds the
	/// planner's badge as a side effect (<see cref="WatchedLineStatus.Adopt"/>).</summary>
	public IReadOnlyList<DisruptionRow> YourLines
	{
		get;
		private set => SetProperty(ref field, value, [nameof(HasYourLines), nameof(HasYourLinesMessage)]);
	} = [];

	public bool HasYourLines => YourLines.Count > 0;

	/// <summary>What the pinned section says when there is nothing to pin: how to watch lines (none watched
	/// yet), or that none of them has a current change.</summary>
	public string YourLinesMessage
	{
		get;
		private set => SetProperty(ref field, value, [nameof(HasYourLinesMessage)]);
	} = string.Empty;

	public bool HasYourLinesMessage => YourLinesMessage.Length > 0;

	public bool ShortTermOnly
	{
		get;
		set
		{
			// Only the provider can tell short-term changes exactly (it compares two lists), so the switch asks again.
			if (SetProperty(ref field, value) && _loaded)
			{
				_ = LoadAsync();
			}
		}
	}

	public string Filter
	{
		get;
		set
		{
			if (SetProperty(ref field, value ?? string.Empty))
			{
				_ = RebuildAsync(true);
			}
		}
	} = string.Empty;

	public bool IsLimited => _only.Count > 0;

	public bool IsBusy { get; private set => SetProperty(ref field, value); }

	public void ApplyQueryAttributes(IDictionary<string, object> query)
	{
		// Opened from a departure: the disruptions of its line (shown in the filter, so it can be cleared).
		if (query.TryGetValue(Routes.LineName, out object? line)
			&& line is string lineName
			&& lineName.Length > 0)
		{
			Filter = lineName;
		}

		if (query.TryGetValue(Routes.ChangeIds, out object? value) && value is string ids)
		{
			_only =
				[.. ids.Split(
					',',
					StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];

			OnPropertyChanged(nameof(IsLimited));
		}

		_ = LoadAsync();
	}

	private void OnProviderChanged(object? sender, string providerId) =>
		OnUi(() =>
		{
			_load?.Cancel();
			_build?.Cancel();

			_providerId = providerId;
			_changes = [];
			_banners = [];
			_rowOf.Clear();
			_only = [with(StringComparer.Ordinal)];
			BuildYourLines();

			if (_loaded)
			{
				_ = LoadAsync();
			}
			else
			{
				_ = RebuildAsync();
			}
		});

	/// <summary>A load is under way (set before <see cref="IsBusy"/>).</summary>
	private bool _loading;

	private async Task LoadAsync()
	{
		if (IsDisposed) return;

		_load?.Cancel();

		var cts = new CancellationTokenSource();
		_load = cts;
		_loading = true;
		IsBusy = true;

		try
		{
			DisruptionReport report = await _network.GetDisruptionsAsync(ShortTermOnly, cts.Token);

			if (cts.IsCancellationRequested || IsDisposed) return;

			Kept.Keep(KeptKey, report);
			_stamp = null;

			Apply(report);
		}
		catch (OperationCanceledException) { }
		catch (Exception ex)
		{
			DiagnosticLog.Write($"Disruptions failed: {ex}");

			// Offline (or the service down): the list this session last had stands, stamped with its time.
			if (Kept.TryGet(KeptKey, out DateTimeOffset at, out DisruptionReport? kept))
			{
				_stamp = string.Format(CultureInfo.CurrentCulture,
					_localization.CurrentStrings.Departures.CachedBoard, Format.Stamp(at));

				Apply(kept, fresh: false);
			}
			else
			{
				ShowFailure(UserError.Text(ex));
			}
		}
		finally
		{
			if (ReferenceEquals(_load, cts))
			{
				_loading = false;
				IsBusy = false;
			}
		}
	}

	// The last list per provider and short-term mode, for the session: what the page shows when it cannot ask.
	private static readonly Recent<DisruptionReport> Kept = new(4);

	private string? _stamp;

	private string KeptKey => $"{_providerId}|{ShortTermOnly}";

	private void Apply(DisruptionReport report, bool fresh = true)
	{
		_changes = report.Changes;
		_rowOf.Clear();
		_loaded = true;

		_banners = report.Banners;

		// The answer the page already has feeds the watched lines' session state (the planner's badge); a kept list
		// does not: it is no news.
		if (fresh)
		{
			WatchedLineStatus.Adopt(_providerId, report);
		}

		BuildYourLines();

		_ = RebuildAsync();
	}

	/// <summary>
	/// Line filter: a name matches a line exactly ("7" is line 7, not 17 or S7; "S 1" is S1); letters alone match every
	/// line with that prefix and a number ("S" is S1, S2, ...).
	/// </summary>
	private static bool MatchesLines(Disruption change, IReadOnlyList<string> names) =>
		names.Any(
			name => LineDisruptions.AffectsLine(change, name)
				|| (name.All(char.IsLetter)
					&& change.Lines.Select(line => BoardFilter.LineKey(line.Name)).Any(
						line => line.Length > name.Length && line.StartsWith(name, StringComparison.Ordinal) && line[name.Length..].All(char.IsDigit))));

	/// <summary>The lines asked for, separated by comma, semicolon or space; letters with a number behind them are one name ("S 1").</summary>
	private static List<string> NamesIn(string filter)
	{
		List<string> names = [];

		foreach (string part in filter.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries))
		{
			bool letters = false;

			foreach (string word in part.Split(' ', StringSplitOptions.RemoveEmptyEntries))
			{
				string key = BoardFilter.LineKey(word);

				if (letters && key.All(char.IsDigit)) names[^1] += key;
				else names.Add(key);

				letters = key.All(char.IsLetter);
			}
		}

		return names;
	}

	/// <summary>
	/// The pinned "Your lines" section: the active route changes that name a watched line of this provider
	/// (the same-line rule), in the provider's own order. Independent of the filter and the short-term switch:
	/// what the passenger watches is never filtered away. The section teaches itself when nothing is watched.
	/// </summary>
	private void BuildYourLines()
	{
		List<string> watched =
				[.. WatchedLines.Load()
						.Where(line => string.Equals(line.ProviderId, _providerId, StringComparison.OrdinalIgnoreCase))
						.Select(line => line.Name)];

		DateTimeOffset now = DateTimeOffset.UtcNow;

		YourLines =
				(List<DisruptionRow>)[.. Once(_changes, now).Where(change => change.IsActiveAt(now)
							&& watched.Any(name => LineDisruptions.AffectsLine(change, name)))
						.Select(change => new DisruptionRow(change) { Owner = this })];

		YourLinesMessage =
				watched.Count == 0
						? _localization.CurrentStrings.WatchedLines.WatchHint
						: YourLines.Count == 0
								? _localization.CurrentStrings.WatchedLines.YourLinesNone
								: string.Empty;
	}

	/// <summary>The VVO sends some messages several times under different ids: what would read the same stands there once.</summary>
	private static IEnumerable<Disruption> Once(IEnumerable<Disruption> changes, DateTimeOffset now) =>
		changes.DistinctBy(change => (change.Title, change.Description, change.PeriodAt(now)?.Begin, change.PeriodAt(now)?.End,
			string.Join(',', change.Lines.Select(line => line.Name))));

	private DisruptionRow RowOf(object source, Func<DisruptionRow> make)
	{
		if (!_rowOf.TryGetValue(source, out DisruptionRow? row))
		{
			row = make();
			row.Owner = this;
			_rowOf[source] = row;
		}

		return row;
	}

	private async Task RebuildAsync(bool debounce = false)
	{
		_build?.Cancel();

		var cts = new CancellationTokenSource();
		_build = cts;

		if (debounce && !await Quietly.DelayAsync(TimeSpan.FromMilliseconds(120), cts.Token)) return;

		List<string> names = NamesIn(Filter);

		IEnumerable<Disruption> source = _changes;

		if (ShortTermOnly)
		{
			source = source.Where(change => !change.IsPlanned);
		}

		if (_only.Count > 0)
		{
			source = source.Where(change => _only.Contains(change.Id));
		}

		if (names.Count > 0)
		{
			source = source.Where(change => MatchesLines(change, names));
		}

		DateTimeOffset now = DateTimeOffset.UtcNow;

		// What applies now comes first, then what is to come, the next one first (each in the provider's order).
		Disruption[] shown =
			[.. Once(source, now).OrderBy(change => change.IsActiveAt(now) ? DateTimeOffset.MinValue : change.PeriodAt(now)?.Begin ?? DateTimeOffset.MaxValue)];

		// General notices of the network lead the list, unless the list is narrowed down.
		List<DisruptionRow> entries =
			[.. names.Count == 0 && _only.Count == 0
					? _banners.Select(banner => RowOf(banner, () => new DisruptionRow(banner)))
					: [],.. shown.Select(change => RowOf(change, () => new DisruptionRow(change)))];

		// In place: a filter keystroke keeps the cards that stay (the list virtualizes, no batches needed).
		CollectionSync.Merge(Rows, entries, ReferenceEquals);

		Message =
			entries.Count == 0 && _loaded ? _localization.CurrentStrings.Disruptions.None : _stamp ?? string.Empty;
	}

	/// <summary>The page is left: every card shows its first lines again.</summary>
	public void Fold()
	{
		foreach (DisruptionRow row in Rows.Concat(YourLines)) row.IsUnfolded = false;
	}

	private async Task OpenAsync(DisruptionRow row)
	{
		try
		{
			await Panes.GoToAsync(Routes.Disruption,
				new ShellNavigationQueryParameters { [Routes.DisruptionData] = row }, this);
		}
		catch (Exception ex) { DiagnosticLog.Write($"Opening a disruption failed: {ex.Message}"); }
	}

	protected override void OnDisposing()
	{
		_load?.Cancel();
		_build?.Cancel();
	}
}
