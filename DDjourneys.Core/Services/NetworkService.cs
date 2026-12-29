using DDjourneys.Core.Models;
using DDjourneys.Core.Providers;
using DDjourneys.Core.Providers.Abstractions;

namespace DDjourneys.Core.Services;

/// <summary>Route changes, stop lines, nearby stops and tariff zones, answered by the selected provider.</summary>
public sealed class NetworkService
{
	private readonly IEnumerable<INetworkInfoProvider> _providers;
	private readonly ProviderRegistry? _registry;
	private readonly LineIndex? _lineIndex;

	public NetworkService(IEnumerable<INetworkInfoProvider> providers, ProviderRegistry? registry = null,
		LineIndex? lineIndex = null)
	{
		_providers = providers;
		_registry = registry;
		_lineIndex = lineIndex;
	}

	private INetworkInfoProvider? Provider =>
		_registry is null ? _providers.FirstOrDefault() : _providers.FirstOrDefault(_registry.IsSelected);

	// The route changes are one answer of about 90 KB (never compressed) that the disruptions page, every line-course map
	// and the watched-line checks all ask for: two minutes old is fresh enough for each of them; a person's pull asks anew.
	private readonly TtlCache<DisruptionReport> _disruptions = new(TimeSpan.FromMinutes(2));

	public async Task<DisruptionReport> GetDisruptionsAsync(bool exactShortTerm = false,
		CancellationToken cancellationToken = default)
	{
		if (Provider is not { } provider) return DisruptionReport.Empty;

		// The exact answer is the same list, better told apart: it serves both.
		if (!exactShortTerm && _disruptions.TryGet($"{provider.GetType().FullName}|{true}", out DisruptionReport exact)) return exact;

		return await _disruptions.GetOrFetchAsync($"{provider.GetType().FullName}|{exactShortTerm}",
			() => provider.GetDisruptionsAsync(exactShortTerm, cancellationToken), report => report.Changes.Count > 0)
			.ConfigureAwait(false);
	}

	/// <summary>The next ask for the route changes goes to the provider (a person pulled to refresh).</summary>
	public void ForgetDisruptions() => _disruptions.Clear();

	public Task<IReadOnlyList<DisruptionLine>> GetDisruptedLinesAsync(
		CancellationToken cancellationToken = default) =>
		Provider is { } provider
			? provider.GetDisruptedLinesAsync(cancellationToken)
			: Task.FromResult<IReadOnlyList<DisruptionLine>>([]);

	// The lines of a stop change with the timetable, not while somebody reads: ten minutes are plenty.
	private readonly TtlCache<IReadOnlyList<StopLine>> _stopLines = new(TimeSpan.FromMinutes(10));

	public async Task<IReadOnlyList<StopLine>> GetStopLinesAsync(Location stop,
		CancellationToken cancellationToken = default)
	{
		if (Provider is not { } provider) return [];

		// Per provider (its ids mean something else elsewhere); a stop without an id is not cached.
		string? key = string.IsNullOrWhiteSpace(stop.Id) ? null : $"{provider.GetType().FullName}|{stop.Id}";

		IReadOnlyList<StopLine> lines = await _stopLines.GetOrFetchAsync(key,
			() => provider.GetStopLinesAsync(stop, cancellationToken), found => found.Count > 0, staleOnFailure: true)
			.ConfigureAwait(false);

		// The lines of a stop are the line search's candidates too (a side effect, never a request of its own).
		if (_lineIndex is not null && provider is IProviderDescriptor described && lines.Count > 0)
		{
			Station seenAt = LineIndex.StopOf(stop);

			foreach (StopLine line in lines)
			{
				_lineIndex.Remember(described.Info.Id, new TransitLine { Name = line.Name, Mode = line.Mode },
					seenAt);
			}
		}

		return lines;
	}

	public Task<IReadOnlyList<NearbyStop>> GetNearbyStopsAsync(double latitude, double longitude,
		int radiusMeters = 500, CancellationToken cancellationToken = default) =>
		Provider is { } provider
			? provider.GetNearbyStopsAsync(latitude, longitude, radiusMeters, cancellationToken)
			: Task.FromResult<IReadOnlyList<NearbyStop>>([]);

	public Task<IReadOnlyList<TariffZoneShape>> GetTariffZonesAsync(
		CancellationToken cancellationToken = default) =>
		Provider is { } provider
			? provider.GetTariffZonesAsync(cancellationToken)
			: Task.FromResult<IReadOnlyList<TariffZoneShape>>([]);

	public Task<IReadOnlyList<TariffZone>> FindTariffZonesAsync(double latitude, double longitude,
		CancellationToken cancellationToken = default) =>
		Provider is { } provider
			? provider.FindTariffZonesAsync(latitude, longitude, cancellationToken)
			: Task.FromResult<IReadOnlyList<TariffZone>>([]);
}
