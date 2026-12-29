using DDjourneys.Core.Models;
using DDjourneys.Core.Providers.Abstractions;

namespace DDjourneys.Core.Services;

/// <summary>
/// Park &amp; ride sites for the map layer: the whole list in one answer, kept for two minutes. A failed or empty answer
/// is not kept, so the next look asks again.
/// </summary>
public sealed class ParkingService(IEnumerable<IParkingProvider> providers)
{
	private readonly IParkingProvider? _provider = providers.FirstOrDefault();
	private readonly TtlCache<IReadOnlyList<ParkingSite>> _cache = new(TimeSpan.FromMinutes(2), 1);
	private readonly SemaphoreSlim _gate = new(1, 1);

	public async Task<IReadOnlyList<ParkingSite>> GetSitesAsync(TimeSpan? timeout = null,
		CancellationToken cancellationToken = default)
	{
		if (_provider is not { } provider) return [];

		// Who comes while a request runs shares its answer.
		await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);

		try
		{
			return await _cache.GetOrFetchAsync("sites", () => provider.GetSitesAsync(timeout, cancellationToken),
				sites => sites.Count > 0).ConfigureAwait(false);
		}
		finally
		{
			_gate.Release();
		}
	}
}
