using System.Text.Json.Nodes;
using DDjourneys.Core.Models;
using DDjourneys.Core.Providers.Vvo.Mapping;
using DDjourneys.Core.Providers.Vvo.Models;
using DDjourneys.Core.Serialization;
using static DDjourneys.Tracking.Schutzengel.SchutzengelWireCodes;
using static DDjourneys.Tracking.Schutzengel.SchutzengelNodeMapper;

namespace DDjourneys.Tracking.Schutzengel;

/// <summary>Transitions between two movement legs: walks, accessibility steps, vehicle changes.</summary>
internal static class SchutzengelTransitionMapper
{
	internal static IReadOnlyList<JsonObject> BuildTransitions(VvoRoute route, Journey journey, int legIndex,
		int nextLegIndex, int rawIndex, int? nextRawIndex)
	{
		List<VvoPartialRoute> transferParts = [];

		if (nextRawIndex is { } nextIndex)
		{
			// The next movement ends the range: nothing in between is one.
			for (int i = rawIndex + 1; i < nextIndex; i++)
			{
				transferParts.Add(route.PartialRoutes[i]);
			}
		}

		JourneyTransfer[] journeyTransfers =
			[.. journey.Transfers.Where(transfer => transfer.PreviousLegIndex >= legIndex && transfer.NextLegIndex <= nextLegIndex)];

		List<JsonObject> result = [];

		for (int index = 0; index < transferParts.Count; index++)
		{
			VvoPartialRoute transferPart = transferParts[index];

			JsonArray path =
				index < journeyTransfers.Length
					? Wire.Array(journeyTransfers[index].Path.Select(point => (JsonNode?)PointObject(point)))
					: [];

			result.Add(
				new JsonObject
				{
					["duration"] = Math.Max(0, transferPart.Duration),
					["sections"] =
						new JsonArray(
							new JsonObject
							{
								["type"] = TransitionType(transferPart.Mot?.Type),
								["category"] = TransportationCategoryTransition,
								["pathOnMap"] = path
							})
				});
		}

		if (result.Count == 0 && nextRawIndex is not null && nextLegIndex < journey.Legs.Count)
		{
			JourneyLeg previous = journey.Legs[legIndex];

			JourneyLeg next = journey.Legs[nextLegIndex];

			if (string.Equals(previous.To.Id, next.From.Id, StringComparison.OrdinalIgnoreCase))
			{
				result.Add(
					new JsonObject
					{
						["duration"] = SyntheticVehicleChangeDuration(previous, next),
						["sections"] =
							new JsonArray(
								new JsonObject
								{
									["type"] = TransitionTypeChangeVehicles,
									["category"] = TransportationCategoryTransition,
									["pathOnMap"] = new JsonArray()
								})
					});
			}
		}

		return result;
	}

	internal static int SyntheticVehicleChangeDuration(JourneyLeg previous, JourneyLeg next)
	{
		StopTime? alighting = previous.Stops.Count > 0 ? previous.Stops[^1] : null;
		StopTime? boarding = next.Stops.Count > 0 ? next.Stops[0] : null;

		TimeSpan? change =
			(boarding?.RealtimeDeparture ?? boarding?.ScheduledDeparture ?? next.EffectiveDeparture)
			- (alighting?.RealtimeArrival ?? alighting?.ScheduledArrival ?? previous.EffectiveArrival);

		return Math.Max(0, (int)(change?.TotalMinutes ?? 0));
	}

	/// <summary>
	/// A ride, told apart as the journey mapper does (transfer instructions first): a "StayForConnection" part may
	/// list stops, but it is the guarantee of the change, not a vehicle.
	/// </summary>
	internal static bool IsMovement(VvoPartialRoute route) =>
		route.RegularStops.Count > 0
		&& !VvoTransferMapper.IsTransfer(route);
}
