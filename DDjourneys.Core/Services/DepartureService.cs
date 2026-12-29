using DDjourneys.Core.Api;
using DDjourneys.Core.Diagnostics;
using DDjourneys.Core.Models;
using DDjourneys.Core.Providers;
using DDjourneys.Core.Providers.Abstractions;
using DDjourneys.Core.Providers.Trias;
using DDjourneys.Core.Providers.Vvo;

namespace DDjourneys.Core.Services;

/// <summary>Departure monitor, answered by the provider the user selected.</summary>
public sealed class DepartureService
{
	private readonly IEnumerable<IDepartureProvider> _providers;
	private readonly ProviderRegistry? _registry;
	private readonly LineIndex? _lineIndex;

	public DepartureService(IEnumerable<IDepartureProvider> providers, ProviderRegistry? registry = null,
		LineIndex? lineIndex = null)
	{
		_providers = providers;
		_registry = registry;
		_lineIndex = lineIndex;
	}

	private IDepartureProvider? Provider =>
		_registry is null ? _providers.FirstOrDefault() : _providers.FirstOrDefault(_registry.IsSelected);

	public bool IsAvailable => Provider is not null;

	/// <summary>
	/// The board of the query's stop. Every board the app sees also says which lines exist, so it feeds the
	/// line search's index (a side effect, never a request of its own) - an arrival board does not: a line may end at a
	/// depot, where nothing departs.
	/// </summary>
	public async Task<DepartureBoard> GetDeparturesAsync(DepartureQuery query,
		CancellationToken cancellationToken = default)
	{
		if (Provider is not { } provider) return DepartureBoard.Empty;

		DepartureBoard? past = await PastBoardAsync(provider, query, cancellationToken).ConfigureAwait(false);

		DepartureBoard board = past ?? await provider.GetDeparturesAsync(query, cancellationToken).ConfigureAwait(false);

		if (_lineIndex is not null && !query.IsArrival && provider is IProviderDescriptor described)
		{
			Station seenAt = query.Stop.ToStation();

			foreach (Departure departure in board.Departures)
			{
				_lineIndex.Remember(described.Info.Id, departure.Line, seenAt);
			}
		}

		return board;
	}

	/// <summary>
	/// The VVO WebAPI cannot show the past: it answers a time that has gone with "time was expired and corrected to
	/// current time" and the board of now (seen in the log, whatever the form of the time). The EFA server behind it
	/// can - through its TRIAS interface, which has the same stops under their DHIDs. So a board for a time in the
	/// past is asked there (timetable times; the real-time state of a departure that has gone is not kept anyway).
	/// A board without rows says that nothing is known; the board of now never stands in for it. Null: not this case.
	/// </summary>
	private async Task<DepartureBoard?> PastBoardAsync(IDepartureProvider provider, DepartureQuery query,
		CancellationToken cancellationToken)
	{
		if (query.Time is not { } at
			|| at >= DateTimeOffset.Now - TimeSpan.FromMinutes(2)
			|| provider is not IProviderDescriptor { Info.Id: VvoProviderInfo.Id }
			|| TriasProvider() is not { } trias)
		{
			return null;
		}

		DepartureBoard board = await TriasBoardAsync(trias, query, at, cancellationToken).ConfigureAwait(false);

		DiagnosticLog.Write($"[Departures] {query.Stop.Name} at {at:dd.MM. HH:mm} is in the past: the TRIAS server answered {board.Departures.Count} rows");

		return board;
	}

	/// <summary>The board of a VVO stop from the TRIAS server.</summary>
	private static async Task<DepartureBoard> TriasBoardAsync(IDepartureProvider trias, DepartureQuery query, DateTimeOffset at, CancellationToken cancellationToken) =>
		await DhidOfAsync(trias, query.Stop, query.TimeoutSeconds, cancellationToken).ConfigureAwait(false) is not { } dhid ? DepartureBoard.Empty
			: await trias.GetDeparturesAsync(
				new DepartureQuery
				{
					Stop =
						new Location
						{
							Id = dhid,
							ProviderId = TriasProviderInfo.Id,
							Name = query.Stop.Name,
							Place = query.Stop.Place,
							Kind = PlaceKind.Stop
						},
					Time = at,
					IsArrival = query.IsArrival,
					Limit = query.Limit,
					Modes = query.Modes,
					TimeoutSeconds = query.TimeoutSeconds
				},
				cancellationToken).ConfigureAwait(false);

	/// <summary>
	/// The same departure as the TRIAS server knows it, with the stops of its run; null when it does not. For a run the VVO
	/// cannot name: it answers a line and a time with the earliest planned run still to come, so one vehicle listed three
	/// hours late hid every other of its line and direction (line 4, 2026-12-29).
	/// </summary>
	public async Task<(Departure Departure, RunDetail Run)?> FindElsewhereAsync(Departure departure, int timeoutSeconds = 15,
		CancellationToken cancellationToken = default)
	{
		if (departure.ProviderData is not null || Provider is not IProviderDescriptor { Info.Id: VvoProviderInfo.Id } || TriasProvider() is not { } trias) return null;

		DateTimeOffset at = departure.Effective < departure.Scheduled ? departure.Effective : departure.Scheduled;

		var query = new DepartureQuery
		{
			Stop = new Location { Id = departure.StopId, ProviderId = VvoProviderInfo.Id, Name = string.Empty, Kind = PlaceKind.Stop },
			IsArrival = departure.IsArrival, Limit = 20, TimeoutSeconds = timeoutSeconds
		};

		DepartureBoard board;

		try { board = await TriasBoardAsync(trias, query, at - TimeSpan.FromMinutes(1), cancellationToken).ConfigureAwait(false); }
		catch (ApiException ex)
		{
			DiagnosticLog.Write($"[Departures] TRIAS has no board for the run of {departure.Line.Name}: {ex.Detail}");

			return null;
		}

		// Both directions may leave in the same minute: "Prohlis" is "Dresden Prohlis Gleisschleife" there.
		Departure? same = board.Departures.FirstOrDefault(row =>
			BoardFilter.LineKey(row.Line.Name) == BoardFilter.LineKey(departure.Line.Name)
			&& Math.Abs((row.Scheduled - departure.Scheduled).TotalSeconds) < 90
			&& departure.Line.Destination is { Length: > 0 } wanted && row.Line.Destination is { Length: > 0 } there
			&& (there.Contains(wanted, StringComparison.OrdinalIgnoreCase) || wanted.Contains(there, StringComparison.OrdinalIgnoreCase)));

		DiagnosticLog.Write($"[Departures] run of {departure.Line.Name} to {departure.Line.Destination} at {departure.Scheduled:HH:mm} asked of TRIAS: {board.Departures.Count} rows, {(same is null ? "not among them" : "found")}");

		return same?.ProviderData is TriasRunData run ? (same, new RunDetail(run.Stops) { OperatingDays = run.OperatingDays }) : null;
	}

	private IDepartureProvider? TriasProvider() =>
		_providers.FirstOrDefault(candidate => candidate is IProviderDescriptor { Info.Id: TriasProviderInfo.Id });

	/// <summary>
	/// The stop's DHID. The number of a VVO id is the DHID's last part, the district in the middle is not in it: TRIAS
	/// names it, asked for the stops around (by name when the stop has no position). A stop it does not name is taken as one
	/// of Dresden ("33000013" is "de:14612:13").
	/// </summary>
	private static async Task<string?> DhidOfAsync(IDepartureProvider trias, Location stop, int timeoutSeconds, CancellationToken cancellationToken)
	{
		static string? Plain(string? id) =>
			id?.Trim().Split(':') is { Length: >= 3 } parts && parts[0].Equals("de", StringComparison.OrdinalIgnoreCase) ? string.Join(':', parts.Take(3)) : null;

		if (Plain(stop.Id) is { } known) return known;
		if (VvoZonePlans.VvoIdOf(stop.Id) is not { } wanted) return null;

		if (trias is ILocationProvider places && (stop.Name.Length > 0 || stop.Latitude is not null))
		{
			TimeSpan timeout = ApiClient.TimeLimit(timeoutSeconds);

			IReadOnlyList<Location> found = stop is { Latitude: { } latitude, Longitude: { } longitude }
				? await places.SearchByCoordinatesAsync(latitude, longitude, timeout, cancellationToken).ConfigureAwait(false)
				: await places.SearchAsync(stop.ToString(), PlaceKinds.Stops, timeout, cancellationToken).ConfigureAwait(false);

			if (found.FirstOrDefault(place => VvoZonePlans.VvoIdOf(place.Id) == wanted) is { } named) return Plain(named.Id);
		}

		return wanted[2..].TrimStart('0') is { Length: > 0 } number ? "de:14612:" + number : null;
	}

	/// <summary>A run belongs to the provider that made the departure (a past board comes from TRIAS).</summary>
	private IDepartureProvider? ProviderOf(Departure departure) =>
		departure.ProviderData is TriasRunData ? TriasProvider() ?? Provider : Provider;

	public Task<IReadOnlyList<RunStop>> GetRunAsync(Departure departure, int timeoutSeconds = 15,
		CancellationToken cancellationToken = default) =>
		ProviderOf(departure) is { } provider
			? provider.GetRunAsync(departure, timeoutSeconds, cancellationToken)
			: Task.FromResult<IReadOnlyList<RunStop>>([]);

	public Task<RunDetail> GetRunDetailAsync(Departure departure, int timeoutSeconds = 15,
		CancellationToken cancellationToken = default) =>
		ProviderOf(departure) is { } provider
			? provider.GetRunDetailAsync(departure, timeoutSeconds, cancellationToken)
			: Task.FromResult(new RunDetail([]));
}
