using DDjourneys.Core.Models;
using DDjourneys.Core.Providers;
using DDjourneys.Core.Providers.Abstractions;

namespace DDjourneys.Core.Services;

/// <summary>Place search, answered by the provider the user selected.</summary>
/// <param name="registry">When given, the provider the user selected answers.</param>
public sealed class LocationService(IEnumerable<ILocationProvider> providers, ProviderRegistry? registry = null)
{
	private ILocationProvider? Provider =>
		registry is null ? providers.FirstOrDefault() : providers.FirstOrDefault(registry.IsSelected);

	/// <summary>Searches for locations matching user input.</summary>
	public Task<IReadOnlyList<Location>> SearchAsync(string query, TimeSpan? timeout = null,
		PlaceKinds kinds = PlaceKinds.Stops, CancellationToken cancellationToken = default) =>
		Provider?.SearchAsync(query, kinds, timeout, cancellationToken) ?? Task.FromResult<IReadOnlyList<Location>>([]);

	/// <summary>
	/// Finds the stops around a position (e.g. the device's), nearest first. Routing needs a stop, so a
	/// position is turned into one this way.
	/// </summary>
	public Task<IReadOnlyList<Location>> SearchByCoordinatesAsync(double latitude, double longitude,
		TimeSpan? timeout = null, CancellationToken cancellationToken = default) =>
		Provider?.SearchByCoordinatesAsync(latitude, longitude, timeout, cancellationToken) ?? Task.FromResult<IReadOnlyList<Location>>([]);

	/// <summary>The address at a position, or null (see <see cref="ILocationProvider.ResolveAddressAsync"/>).</summary>
	public Task<Location?> ResolveAddressAsync(double latitude, double longitude, TimeSpan? timeout = null,
		CancellationToken cancellationToken = default) =>
		Provider?.ResolveAddressAsync(latitude, longitude, timeout, cancellationToken) ?? Task.FromResult<Location?>(null);

	/// <summary>A free point (see <see cref="ILocationProvider.PointAt"/>); null without a provider.</summary>
	public Location? PointAt(double latitude, double longitude, string name) => Provider?.PointAt(latitude, longitude, name);
}
