using DDjourneys.Core.Models;

namespace DDjourneys.Core.Providers.Abstractions;

/// <summary>What a transport authority publishes about its network besides timetables.</summary>
public interface INetworkInfoProvider
{
	/// <summary>Route changes (short-term ones included) and notices; <paramref name="exactShortTerm"/> tells short-term changes apart exactly, at the cost of a second request.</summary>
	Task<DisruptionReport> GetDisruptionsAsync(bool exactShortTerm = false,
		CancellationToken cancellationToken = default);

	/// <summary>Lines that currently have a route change.</summary>
	Task<IReadOnlyList<DisruptionLine>> GetDisruptedLinesAsync(CancellationToken cancellationToken = default);

	/// <summary>Lines that serve a stop, with their directions.</summary>
	Task<IReadOnlyList<StopLine>> GetStopLinesAsync(Location stop,
		CancellationToken cancellationToken = default);

	/// <summary>Stops within <paramref name="radiusMeters"/> of a position, nearest first.</summary>
	Task<IReadOnlyList<NearbyStop>> GetNearbyStopsAsync(double latitude, double longitude,
		int radiusMeters = 500, CancellationToken cancellationToken = default);

	/// <summary>
	/// The tariff zones as shapes for the map, in zone-number order; empty when the provider publishes no
	/// outlines (the default: only the VVO WebAPI has <c>map/polygons</c>).
	/// </summary>
	Task<IReadOnlyList<TariffZoneShape>> GetTariffZonesAsync(CancellationToken cancellationToken = default)
		=> Task.FromResult<IReadOnlyList<TariffZoneShape>>([]);

	/// <summary>The tariff zones a position lies in: none, one, or both in a border area.</summary>
	Task<IReadOnlyList<TariffZone>> FindTariffZonesAsync(double latitude, double longitude,
		CancellationToken cancellationToken = default);
}
