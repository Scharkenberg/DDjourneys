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
public sealed record DisruptionLineRow(
	DisruptionLine Line)
{
	public string Name =>
		Line.Name;

	public ChipLook Look =>
		ModeChips.For(Line.Mode);
}


/// <summary>
/// One entry of the list: a route change or a general notice of the network. The list shows the title, the lines,
/// the period and a short excerpt; the full text opens on its own page, so nothing in the list changes height or
/// moves when an entry is tapped.
/// </summary>
public sealed partial class DisruptionRow : ObservableObject
{
	/// <summary>The page view model whose commands the row's buttons run (bound directly: no ancestor lookup per row).</summary>
	public DisruptionsViewModel? Owner { get; init; }

	private const int ExcerptLength = 160;

	private readonly Disruption? _change;

	public DisruptionRow(Disruption change)
	{
		ArgumentNullException.ThrowIfNull(change);

		_change = change;

		Id = change.Id;
		Title = change.Title;
		Description = change.Description;
		Html = HtmlOf(change.DescriptionHtml, change.Description);

		Lines =
			(List<DisruptionLineRow>)[.. change.Lines.Select(line => new DisruptionLineRow(line))];
	}

	public DisruptionRow(NetworkBanner banner)
	{
		ArgumentNullException.ThrowIfNull(banner);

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

	public bool HasLines =>
		Lines.Count > 0;

	public bool AffectsRouting =>
		_change?.AffectsRouting == true;

	public string KindText
	{
		get
		{
			DisruptionsStrings strings =
				LocalizationService.Current.CurrentStrings.Disruptions;

			return IsBanner
				? strings.Notices
				: _change!.IsPlanned
					? strings.Planned
					: strings.ShortTerm;
		}
	}

	/// <summary>First part of the description on one line, for the list.</summary>
	public string Excerpt
	{
		get
		{
			string text =
				string.Join(
					" ",
					Description.Split(
						['\r', '\n', '\t', ' '],
						StringSplitOptions.RemoveEmptyEntries));

			return text.Length <= ExcerptLength
				? text
				: text[..ExcerptLength].TrimEnd() + "…";
		}
	}

	public bool HasExcerpt =>
		Excerpt.Length > 0;

	/// <summary>The first validity period, as "from – until".</summary>
	public string? PeriodText
	{
		get
		{
			DisruptionPeriod? period =
				_change is { Periods: [var first, ..] }
					? first
					: null;

			if (period is null)
			{
				return null;
			}

			DisruptionsStrings strings =
				LocalizationService.Current.CurrentStrings.Disruptions;

			string? begin = Stamp(period.Begin);
			string? end = Stamp(period.End);

			return (begin, end) switch
			{
				(not null, not null) =>
					string.Format(CultureInfo.CurrentCulture, strings.Range, begin, end),
				(not null, null) =>
					string.Format(CultureInfo.CurrentCulture, strings.From, begin),
				(null, not null) =>
					string.Format(CultureInfo.CurrentCulture, strings.Until, end),
				_ => null
			};
		}
	}

	public bool HasPeriod =>
		PeriodText is not null;

	public string Summary =>
		string.Join(
			", ",
			new[] { KindText, Title, PeriodText }.Where(part => !string.IsNullOrEmpty(part)));

	private static string HtmlOf(string html, string plain)
	{
		if (!string.IsNullOrWhiteSpace(html))
		{
			return html;
		}

		return string.Concat(
			plain
				.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
				.Select(line => $"<p>{System.Net.WebUtility.HtmlEncode(line)}</p>"));
	}

	private static string? Stamp(DateTimeOffset? value) =>
		value is { } moment
			? Format.ToWall(moment).ToString("g", CultureInfo.CurrentCulture)
			: null;
}


/// <summary>
/// Route changes of the network (rc): construction, detours and short-term disruptions, filterable by line
/// and, when opened from a departure, limited to the changes of that departure.
/// </summary>
public sealed partial class DisruptionsViewModel : DisposableViewModel, IQueryAttributable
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

	// Rows reach the screen in small batches: building dozens of cards in one go freezes the page.
	private const int BatchSize = 10;

	public DisruptionsViewModel(
		NetworkService network,
		ProviderRegistry providers)
	{
		ArgumentNullException.ThrowIfNull(network);
		ArgumentNullException.ThrowIfNull(providers);

		_network = network;
		_localization = LocalizationService.Current;
		_providerId = providers.SelectedId;

		// Messages and line ids belong to one provider: a switch drops them and loads the new provider's.
		Subscribe(
			() => providers.SelectionChanged += OnProviderChanged,
			() => providers.SelectionChanged -= OnProviderChanged);

		RefreshCommand =
			new AsyncCommand(
				LoadAsync);

		ShowAllCommand =
			new Command(
				() =>
				{
					_only = [with(StringComparer.Ordinal)];
					OnPropertyChanged(nameof(IsLimited));
					_ = RebuildAsync();
				});

		OpenCommand =
			new AsyncCommand<DisruptionRow>(
				OpenAsync);
	}

	public AsyncCommand RefreshCommand { get; }

	public Command ShowAllCommand { get; }

	/// <summary>Opens the full text of an entry on its own page.</summary>
	public AsyncCommand<DisruptionRow> OpenCommand { get; }

	public ObservableCollection<DisruptionRow> Rows { get; } = [];

	/// <summary>The watched lines' own active disruptions, pinned above the list (B4). Their state feeds the
	/// planner banner and the settings row as a side effect (<see cref="WatchedLineStatus.Adopt"/>).</summary>
	public IReadOnlyList<DisruptionRow> YourLines
	{
		get;

		private set
		{
			if (SetProperty(ref field, value))
			{
				OnPropertyChanged(nameof(HasYourLines));
				OnPropertyChanged(nameof(HasYourLinesMessage));
			}
		}
	} = [];

	public bool HasYourLines =>
		YourLines.Count > 0;

	/// <summary>What the pinned section says when there is nothing to pin: how to watch lines (none watched
	/// yet), or that none of them has a current change.</summary>
	public string YourLinesMessage
	{
		get;

		private set
		{
			if (SetProperty(ref field, value))
			{
				OnPropertyChanged(nameof(HasYourLinesMessage));
			}
		}
	} = string.Empty;

	public bool HasYourLinesMessage =>
		YourLinesMessage.Length > 0;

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

	public bool IsLimited =>
		_only.Count > 0;

	public bool IsBusy
	{
		get;
		private set => SetProperty(ref field, value);
	}

	public string Message
	{
		get;

		private set
		{
			if (SetProperty(ref field, value))
			{
				MessageIsError = false;
			}
		}
	} = string.Empty;

	/// <summary>The message says a load failed (the status block then offers "Try again").</summary>
	public bool MessageIsError
	{
		get;
		private set => SetProperty(ref field, value);
	}

	public void ApplyQueryAttributes(
		IDictionary<string, object> query)
	{
		// Opened from a departure: the disruptions of its line (shown in the filter, so it can be cleared).
		if (query.TryGetValue(Routes.LineName, out object? line)
			&& line is string lineName
			&& lineName.Length > 0)
		{
			Filter = lineName;
		}

		if (query.TryGetValue(Routes.ChangeIds, out object? value)
			&& value is string ids)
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
		MainThread.BeginInvokeOnMainThread(
			() =>
			{
				if (IsDisposed)
				{
					return;
				}

				_load?.Cancel();
				_build?.Cancel();

				_providerId = providerId;
				_changes = [];
				_banners = [];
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

	private async Task LoadAsync()
	{
		if (IsDisposed)
		{
			return;
		}

		_load?.Cancel();

		var cts = new CancellationTokenSource();
		_load = cts;
		IsBusy = true;

		try
		{
			DisruptionReport report =
				await _network.GetDisruptionsAsync(
					ShortTermOnly,
					cts.Token);

			if (cts.IsCancellationRequested || IsDisposed)
			{
				return;
			}

			_changes = report.Changes;
			_loaded = true;

			_banners = report.Banners;

			// The answer the page already has feeds the watched lines' session state (banner, settings row).
			WatchedLineStatus.Adopt(_providerId, report);
			BuildYourLines();

			_ = RebuildAsync();
		}
		catch (OperationCanceledException)
		{
		}
		catch (Exception ex)
		{
			DiagnosticLog.Write($"Disruptions failed: {ex}");

			Message =
				UserError.Text(ex);
			MessageIsError = true;
		}
		finally
		{
			if (ReferenceEquals(_load, cts))
			{
				IsBusy = false;
			}
		}
	}

	/// <summary>
	/// Line filter: names separated by comma, semicolon or space. A name matches a line exactly ("7" is line 7, not
	/// 17 or S7); letters alone match every line with that prefix and a number ("S" is S1, S2, ...).
	/// </summary>
	private static bool MatchesLines(
		Disruption change,
		string[] names) =>
		change.Lines.Any(
			line => names.Any(
				name => string.Equals(line.Name, name, StringComparison.CurrentCultureIgnoreCase)
					|| (name.All(char.IsLetter)
						&& line.Name.Length > name.Length
						&& line.Name.StartsWith(name, StringComparison.CurrentCultureIgnoreCase)
						&& line.Name[name.Length..].All(char.IsDigit))));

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
				(List<DisruptionRow>)[.. _changes
						.Where(change => change.IsActiveAt(now)
							&& watched.Any(name => LineDisruptions.AffectsLine(change, name)))
						.Select(change => new DisruptionRow(change) { Owner = this })];

		YourLinesMessage =
				watched.Count == 0
						? _localization.CurrentStrings.WatchedLines.WatchHint
						: YourLines.Count == 0
								? _localization.CurrentStrings.WatchedLines.YourLinesNone
								: string.Empty;
	}

	private async Task RebuildAsync(
		bool debounce = false)
	{
		_build?.Cancel();

		var cts = new CancellationTokenSource();
		_build = cts;

		try
		{
			if (debounce)
			{
				if (!await Quietly.DelayAsync(TimeSpan.FromMilliseconds(250), cts.Token))
				{
					return;
				}
			}

			string[] names =
				Filter.Split(
					[',', ';', ' '],
					StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

			IEnumerable<Disruption> source = _changes;

			if (ShortTermOnly)
			{
				source = source.Where(change => !change.IsPlanned);
			}

			if (_only.Count > 0)
			{
				source = source.Where(change => _only.Contains(change.Id));
			}

			if (names.Length > 0)
			{
				source = source.Where(change => MatchesLines(change, names));
			}

			Disruption[] shown = [.. source];

			// General notices of the network lead the list, unless the list is narrowed down.
			DisruptionRow[] entries =
				[
					.. names.Length == 0 && _only.Count == 0
						? _banners.Select(banner => new DisruptionRow(banner) { Owner = this })
						: [],
					.. shown.Select(change => new DisruptionRow(change) { Owner = this })
				];

			Rows.Clear();

			for (int i = 0; i < entries.Length; i += BatchSize)
			{
				if (cts.Token.IsCancellationRequested)
				{
					return;
				}

				foreach (DisruptionRow row in entries.Skip(i).Take(BatchSize))
				{
					Rows.Add(row);
				}

				if (i + BatchSize < entries.Length)
				{
					if (!await Quietly.DelayAsync(TimeSpan.FromMilliseconds(16), cts.Token))
					{
						return;
					}
				}
			}

			Message =
				entries.Length == 0 && _loaded
					? _localization.CurrentStrings.Disruptions.None
					: string.Empty;
		}
		catch (OperationCanceledException)
		{
		}
	}

	private async Task OpenAsync(DisruptionRow row)
	{
		if (row is null)
		{
			return;
		}

		try
		{
			await Shell.Current.GoToAsync(
				Routes.Disruption,
				new ShellNavigationQueryParameters
				{
					[Routes.DisruptionData] = row
				});
		}
		catch (Exception ex)
		{
			DiagnosticLog.Write($"Opening a disruption failed: {ex.Message}");
		}
	}

	protected override void OnDisposing()
	{
		_load?.Cancel();
		_build?.Cancel();
	}
}
