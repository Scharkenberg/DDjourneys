using DDjourneys.Core.Diagnostics;
using DDjourneys.Core.Models;
using DDjourneys.Core.Providers.Abstractions;
using DDjourneys.Core.Providers.Vvo.Mapping;
using DDjourneys.Core.Providers.Vvo.Models;
using DDjourneys.Core.Providers.Vvo.Requests;
using Location = DDjourneys.Core.Models.Location;

namespace DDjourneys.Core.Providers.Vvo;

/// <summary>Provides location search using the VVO WebAPI.</summary>
public sealed class VvoLocationProvider(VvoApiClient apiClient) : ILocationProvider, IProviderDescriptor
{
	/// <inheritdoc />
	public ProviderInfo Info => VvoProviderInfo.Value;

	/// <inheritdoc />
	public Task<IReadOnlyList<Location>> SearchAsync(string query, TimeSpan? timeout = null,
		CancellationToken cancellationToken = default) =>
		SearchAsync(query, PlaceKinds.Stops, timeout, cancellationToken);

	/// <summary>
	/// PointFinder with <c>stopsOnly=false</c> also finds addresses and points of interest; the router
	/// takes their ids as origin and destination and plans the walk to the nearest stop itself.
	/// </summary>
	public async Task<IReadOnlyList<Location>> SearchAsync(string query, PlaceKinds kinds,
		TimeSpan? timeout = null, CancellationToken cancellationToken = default)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(query);

		kinds |= PlaceKinds.Stops;

		bool places = (kinds & (PlaceKinds.Addresses | PlaceKinds.Pois)) != 0;

		VvoPointResponse? response = await apiClient.FindPointsAsync(query,
			new VvoPointFinderOptions { StopsOnly = !places }, timeout,
			cancellationToken).ConfigureAwait(false);

		if (response is null) return [];

		return
			[.. response.Points
				.Where(point => !string.IsNullOrWhiteSpace(point.Id) && !string.IsNullOrWhiteSpace(point.Name))
				.Where(point => kinds.HasFlag(point.Kind.ToFlag())).Select(Map)];
	}

	/// <inheritdoc />
	public async Task<IReadOnlyList<Location>> SearchByCoordinatesAsync(double latitude, double longitude,
		TimeSpan? timeout = null, CancellationToken cancellationToken = default)
	{
		if (!VvoCoordinateConverter.TryToGk4(latitude, longitude, out (double Easting, double Northing) gk4))
		{
			return [];
		}

		VvoPointResponse? response = await apiClient.FindPointsByCoordinatesAsync(gk4.Easting, gk4.Northing,
			timeout, cancellationToken).ConfigureAwait(false);

		if (response is null) return [];

		// Stops only (the VVO router has no use for a bare coordinate), nearest first; a stop
		// without coordinates cannot be ranked and goes last.
		return
			[.. response.Points.Where(point => point.IsStop && !string.IsNullOrWhiteSpace(point.Name))
				.Select(Map).OrderBy(stop => DistanceSquared(stop, latitude, longitude))];
	}

	/// <inheritdoc />
	public async Task<Location?> ResolveAddressAsync(double latitude, double longitude,
		TimeSpan? timeout = null, CancellationToken cancellationToken = default)
	{
		if (!VvoCoordinateConverter.TryToGk4(latitude, longitude, out (double Easting, double Northing) gk4))
		{
			return null;
		}

		VvoPointResponse? response = await apiClient.FindPointsByCoordinatesAsync(gk4.Easting, gk4.Northing,
			timeout, cancellationToken).ConfigureAwait(false);

		if (response is null)
		{
			DiagnosticLog.Write("[VVO position] no PointFinder response");

			return null;
		}

		IReadOnlyList<VvoPoint> points = response.Points;

		DiagnosticLog.Write(
			$"[VVO position] {points.Count} entries: "
			+ string.Join(" ; ", points.Take(5).Select(point => $"{point.Kind}:{point.Id}={point.Name}")));

		// The first entry of a coordinate query is the next point on a road (type "c"), up to 400 metres away, named after
		// the address there. The name is good, the place is the position itself.
		if (points.FirstOrDefault(point => point.Kind == PlaceKind.Coordinate && !string.IsNullOrWhiteSpace(point.Name)) is { } road)
		{
			Location near = Map(road);

			return PointAt(latitude, longitude, near.Name, near.Place);
		}

		// Stops and points of interest are not "where the user is".
		return points
			.Where(point => point.Kind == PlaceKind.Address && !string.IsNullOrWhiteSpace(point.Name))
			.Select(Map).OrderBy(address => DistanceSquared(address, latitude, longitude)).FirstOrDefault();
	}

	/// <summary>
	/// The router starts and ends exactly at a point given as <c>coord:easting:y:NAV4:name</c>, y being counted from 6 160 000
	/// southwards. The name comes back as sent; a colon in it breaks the request.
	/// </summary>
	public Location PointAt(double latitude, double longitude, string name) => PointAt(latitude, longitude, name, null);

	private static Location PointAt(double latitude, double longitude, string name, string? place) =>
		new()
		{
			Id = VvoCoordinateConverter.TryToGk4(latitude, longitude, out (double Easting, double Northing) gk4)
				? FormattableString.Invariant($"coord:{gk4.Easting:F0}:{6_160_000 - gk4.Northing:F0}:NAV4:{name.Replace(':', ' ').Replace('|', ' ')}") : null,
			ProviderId = VvoProviderInfo.Id,
			Name = name,
			Place = place,
			Kind = PlaceKind.Coordinate,
			Latitude = latitude,
			Longitude = longitude
		};

	// Equirectangular approximation: only the order matters, and distances here are a few hundred metres.
	private static double DistanceSquared(Location stop, double latitude, double longitude)
	{
		if (stop.Latitude is not { } stopLatitude || stop.Longitude is not { } stopLongitude)
		{
			return double.MaxValue;
		}

		double dy = stopLatitude - latitude;
		double dx = (stopLongitude - longitude) * Math.Cos(latitude * Math.PI / 180);

		return (dx * dx) + (dy * dy);
	}

	/// <summary>
	/// Maps one PointFinder entry. The geometry the API returned is kept (converted to WGS84); a point
	/// without usable coordinates (the API sends "0" for some entries) simply has none.
	/// </summary>
	public static Location Map(VvoPoint point)
	{
		bool hasCoordinates = VvoCoordinateConverter.TryFromPointFields(point.Coordinate1, point.Coordinate2,
			out (double Latitude, double Longitude) coordinates);

		return new Location
		{
			Id = point.Id,
			ProviderId = VvoProviderInfo.Id,
			Name = point.Name ?? string.Empty,
			Kind = point.Kind,
			Place = VvoPlaces.Resolve(point.Place, point.Kind),
			Latitude = hasCoordinates ? coordinates.Latitude : null,
			Longitude = hasCoordinates ? coordinates.Longitude : null
		};
	}
}
