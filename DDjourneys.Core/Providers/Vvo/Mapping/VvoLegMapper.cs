using System.Globalization;
using DDjourneys.Core.Models;
using DDjourneys.Core.Providers.Vvo.Models;
using DDjourneys.Core.Providers.Vvo.Parsing;

namespace DDjourneys.Core.Providers.Vvo.Mapping;

/// <summary>One movement leg of a VVO route: stops, line, vehicle, times, platforms.</summary>
public static class VvoLegMapper
{
	public static JourneyLeg MapLeg(VvoPartialRoute route, Station? previousDestination, Station? nextOrigin,
		bool routeCancelled, IReadOnlyList<(double Latitude, double Longitude)> path)
	{
		StopTime[] stops = [.. route.RegularStops.Select(VvoStopMapper.MapStop)];

		StopTime? firstStop = stops.FirstOrDefault();
		StopTime? lastStop = stops.LastOrDefault();

		Station from =
			firstStop?.Station ?? previousDestination ?? nextOrigin
			?? throw new InvalidOperationException("Cannot determine location of VVO non-stop leg.");

		Station to = lastStop?.Station ?? nextOrigin ?? from;

		return new JourneyLeg
		{
			Mode = VvoModeMapper.MapMode(route.Mot),
			From = from,
			To = to,
			Stops = stops,
			Line = MapLine(route),
			Vehicle = MapVehicle(route),
			ScheduledDeparture = firstStop?.ScheduledDeparture,
			RealtimeDeparture = firstStop?.RealtimeDeparture,
			ScheduledArrival = lastStop?.ScheduledArrival,
			RealtimeArrival = lastStop?.RealtimeArrival,
			ProviderData = route,
			DeparturePlatform = firstStop?.Platform,
			DeparturePlatformKind = firstStop?.PlatformKind ?? PlatformKind.Unknown,
			ArrivalPlatform = lastStop?.Platform,
			ArrivalPlatformKind = lastStop?.PlatformKind ?? PlatformKind.Unknown,
			IsCancelled = route.TripCancelled || routeCancelled,
			Path = path,
			Id = route.PartialRouteId.ToString(CultureInfo.InvariantCulture),
			BookingContact = string.IsNullOrWhiteSpace(route.BookingLink) ? null : route.BookingLink.Trim(),
			Notices = VvoNoticeParser.Parse(route.Infos)
		};
	}

	public static TransitLine? MapLine(VvoPartialRoute route)
	{
		if (route.Mot is null) return null;

		return new TransitLine
		{
			Name = route.Mot.Name ?? string.Empty,
			Mode = VvoModeMapper.MapMode(route.Mot),
			Operator = route.Mot.TransportationCompany ?? route.Mot.Diva?.Network,
			Destination = route.Mot.Direction,
			DirectionId = route.Mot.Diva?.Number
		};
	}

	public static Vehicle? MapVehicle(VvoPartialRoute route)
	{
		if (route.Mot is null) return null;

		return new Vehicle
		{
			Id = route.Mot.StatelessId,
			Name = route.Mot.TrainNumber ?? route.Mot.Name,
			Operator = route.Mot.TransportationCompany ?? route.Mot.Diva?.Network,
			OperatorCode = route.Mot.OperatorCode,
			ProductName = route.Mot.ProductName,
			DlId = route.Mot.DlId,
			StatelessId = route.Mot.StatelessId,
			Occupancy = VvoModeMapper.MapOccupancy(route.Mot.Occupancy)
		};
	}
}
