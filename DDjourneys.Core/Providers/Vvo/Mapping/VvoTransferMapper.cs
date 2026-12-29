using DDjourneys.Core.Models;
using DDjourneys.Core.Providers.Vvo.Models;
using DDjourneys.Core.Providers.Vvo.Parsing;

namespace DDjourneys.Core.Providers.Vvo.Mapping;

/// <summary>
/// Transfer instructions (Footpath, StayForConnection, Mobility): classification, kind, waiting time.
/// </summary>
public static class VvoTransferMapper
{
	public static bool IsTransfer(VvoPartialRoute route)
	{
		string? type = route.Mot?.Type;

		if (string.Equals(type, "StayForConnection", StringComparison.OrdinalIgnoreCase)) return true;

		if (string.Equals(type, "Footpath", StringComparison.OrdinalIgnoreCase)) return true;

		// Accessibility movement inside a transfer (stairs, a lift), not transport.
		return type?.StartsWith("Mobility", StringComparison.OrdinalIgnoreCase) == true;
	}

	/// <summary>"StayForConnection": the connecting vehicle waits for the arriving one.</summary>
	public static bool IsEnsuredConnection(VvoPartialRoute route) =>
		string.Equals(route.Mot?.Type, "StayForConnection", StringComparison.OrdinalIgnoreCase);

	/// <summary>
	/// The way between a place that is no stop and the road, in whole minutes: the VVO draws it as the straight first (or
	/// last) piece of the line and counts it neither in the walk's minutes nor in the route's.
	/// </summary>
	public static TimeSpan OffRoad(Location? place, IReadOnlyList<(double Latitude, double Longitude)> path, bool atStart, WalkingPace pace)
	{
		if (path.Count < 2 || place is null or { Kind: PlaceKind.Stop }) return TimeSpan.Zero;

		(double Latitude, double Longitude) point = path[atStart ? 0 : ^1], road = path[atStart ? 1 : ^2];
		double meters = GeoMath.DistanceMeters(point.Latitude, point.Longitude, road.Latitude, road.Longitude);

		return TimeSpan.FromMinutes(Math.Round(JourneyFeasibility.WalkTime(meters, pace).TotalMinutes, MidpointRounding.AwayFromZero));
	}

	/// <summary>
	/// A transfer names no stops of its own: its place comes from the rides around it, at least one of which exists.
	/// </summary>
	public static JourneyTransfer MapTransfer(VvoPartialRoute route, IReadOnlyList<JourneyLeg> legs,
		int? previousLegIndex, int? nextLegIndex, IReadOnlyList<(double Latitude, double Longitude)> path)
	{
		JourneyLeg? previousLeg = previousLegIndex is { } previous ? legs[previous] : null;
		JourneyLeg? nextLeg = nextLegIndex is { } next ? legs[next] : null;

		StopTime? arrivalStop = previousLeg?.Stops.LastOrDefault();
		StopTime? departureStop = nextLeg?.Stops.FirstOrDefault();
		bool ensured = IsEnsuredConnection(route);

		return new JourneyTransfer
		{
			Location = previousLeg?.To ?? nextLeg!.From,
			Duration = TimeSpan.FromMinutes(Math.Max(0, route.Duration)),
			WaitingTime =
				ensured && departureStop?.EffectiveDeparture - arrivalStop?.EffectiveArrival is { } wait && wait >= TimeSpan.Zero
					? wait
					: null,
			Kind =
				ensured ? TransferKind.Waiting
				: string.Equals(route.Mot?.Type, "Footpath", StringComparison.OrdinalIgnoreCase) ? TransferKind.Walk
				: TransferKind.Accessibility,
			IsGuaranteed = ensured || !route.ChangeoverEndangered,
			IsEnsured = ensured,
			ProviderData = route,
			ArrivalPlatform = arrivalStop?.Platform ?? previousLeg?.ArrivalPlatform,
			ArrivalPlatformKind =
				arrivalStop?.Platform is not null
					? arrivalStop.PlatformKind
					: previousLeg?.ArrivalPlatformKind ?? PlatformKind.Unknown,
			DeparturePlatform = departureStop?.Platform ?? nextLeg?.DeparturePlatform,
			DeparturePlatformKind =
				departureStop?.Platform is not null
					? departureStop.PlatformKind
					: nextLeg?.DeparturePlatformKind ?? PlatformKind.Unknown,
			PreviousLegIndex = previousLegIndex,
			NextLegIndex = nextLegIndex,
			Path = path,
			Notices = VvoNoticeParser.Parse(route.Infos)
		};
	}
}
