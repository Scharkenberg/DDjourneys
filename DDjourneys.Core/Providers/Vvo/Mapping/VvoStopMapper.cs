using DDjourneys.Core.Models;
using DDjourneys.Core.Providers.Vvo.Models;

namespace DDjourneys.Core.Providers.Vvo.Mapping;

/// <summary>
/// Stops and places: VVO stops and searched locations to <see cref="Station"/>/<see cref="StopTime"/>, incl. coordinates.
/// </summary>
public static class VvoStopMapper
{
	public static Station? ToStation(Location? location) =>
		location is null ? null : new Station
			{
				Id = location.Id ?? string.Empty,
				ProviderId =
					string.IsNullOrWhiteSpace(location.ProviderId) ? VvoProviderInfo.Id : location.ProviderId,
				Name = location.Name,
				Place = location.Place,
				Latitude = location.Latitude,
				Longitude = location.Longitude
			};

	/// <summary>
	/// A searched location (suburb, address, point of interest) often comes without a city.
	/// The stop it leads to is at most a short walk away, so that stop's city is used instead.
	/// </summary>
	public static Station? WithPlaceFrom(Station? searched, Station adjacentStop)
	{
		if (searched is null
			|| !string.IsNullOrWhiteSpace(searched.Place)
			|| string.IsNullOrWhiteSpace(adjacentStop.Place))
		{
			return searched;
		}

		return new Station
		{
			Id = searched.Id,
			ProviderId = searched.ProviderId,
			Name = searched.Name,
			Place = adjacentStop.Place,
			Latitude = searched.Latitude,
			Longitude = searched.Longitude
		};
	}

	public static Station? GetFirstStation(VvoPartialRoute route) =>
		route.RegularStops.Count > 0 ? MapStop(route.RegularStops[0]).Station : null;

	public static StopTime MapStop(VvoStop stop)
	{
		bool hasPosition = VvoCoordinateConverter.TryFromPair(stop.Latitude, stop.Longitude,
			out (double Latitude, double Longitude) position);

		PlatformKind platformKind = StopLabel.KindOf(stop.Platform?.Type);
		bool arrivalCancelled = VvoStopStates.IsCancelled(stop.ArrivalState);
		bool departureCancelled = VvoStopStates.IsCancelled(stop.DepartureState);

		return new StopTime
		{
			Station =
				new Station
				{
					Id = stop.DataId ?? string.Empty,
					ProviderId = VvoProviderInfo.Id,
					Name = stop.Name ?? string.Empty,
					Place = VvoPlaces.Resolve(stop.Place),
					Latitude = hasPosition ? position.Latitude : null,
					Longitude = hasPosition ? position.Longitude : null,
					Platform = stop.Platform?.Name,
					PlatformKind = platformKind
				},
			ScheduledArrival = stop.ArrivalTime,
			RealtimeArrival = stop.ArrivalRealTime,
			ScheduledDeparture = stop.DepartureTime,
			RealtimeDeparture = stop.DepartureRealTime,
			Platform = stop.Platform?.Name,
			PlatformKind = platformKind,
			ProviderData = stop,
			IsCancelled = arrivalCancelled || departureCancelled,
			IsArrivalCancelled = arrivalCancelled,
			IsDepartureCancelled = departureCancelled,
			Occupancy = VvoModeMapper.MapOccupancy(stop.Occupancy)
		};
	}
}
