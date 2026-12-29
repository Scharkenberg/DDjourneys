using System.Globalization;
using System.Text.Json.Nodes;
using DDjourneys.Core.Diagnostics;
using DDjourneys.Core.Models;

namespace DDjourneys.Support;

/// <summary>One ride of a followed journey, as much of it as is needed to look its vehicle up again.</summary>
public sealed record FollowedRide(string Line, TransitMode Mode, string? Destination,
	DateTimeOffset? Departure, DateTimeOffset? Arrival, Station From, Station? To = null)
{
	/// <summary>A leg for <c>LegRunResolver</c> (the stops, the line and the scheduled times).</summary>
	public JourneyLeg ToLeg() =>
		new()
		{
			Mode = Mode,
			From = From,
			To = To ?? From,
			ScheduledDeparture = Departure,
			ScheduledArrival = Arrival,
			Line = new TransitLine { Name = Line, Mode = Mode, Destination = Destination }
		};
}

/// <summary>
/// The rides of the followed journeys, kept on the device: the tracking service knows stops by name, but looking the
/// vehicles up (and drawing them on a map) needs the boarding stops with their ids. Written when a journey is followed,
/// dropped when it is no longer followed. JSON by hand (no reflection).
/// </summary>
public static class FollowedRides
{
	// Parsed once per plan (the overview page asks every few seconds while a journey is under way).
	private static readonly Lock CacheGate = new();
	private static readonly Dictionary<string, IReadOnlyList<FollowedRide>> RidesByPlan = new(StringComparer.Ordinal);

	private static readonly PlanStore Store =
		new(
			"tracking.rides",
			"rides",
			planId =>
			{
				lock (CacheGate)
				{
					RidesByPlan.Remove(planId);
				}
			});

	public static void Save(string planId, Journey journey)
	{
		JsonArray rides = [];

		foreach (JourneyLeg leg in journey.Legs.Where(leg => leg.IsRide && leg.Line is not null))
		{
			rides.Add((JsonNode)
				new JsonObject
				{
					["Line"] = leg.Line!.Name,
					["Mode"] = (int)leg.Mode,
					["Destination"] = leg.Line.Destination,
					["Departure"] = Stamp(leg.ScheduledDeparture),
					["Arrival"] = Stamp(leg.ScheduledArrival),
					["StopId"] = leg.From.Id,
					["ProviderId"] = leg.From.ProviderId,
					["StopName"] = leg.From.Name,
					["StopPlace"] = leg.From.Place,
					["Latitude"] = leg.From.Latitude,
					["Longitude"] = leg.From.Longitude,
					["ToId"] = leg.To.Id,
					["ToName"] = leg.To.Name,
					["ToPlace"] = leg.To.Place,
					["ToLatitude"] = leg.To.Latitude,
					["ToLongitude"] = leg.To.Longitude
				});
		}

		Store.Set(planId, rides);
	}

	public static IReadOnlyList<FollowedRide> Load(string planId)
	{
		lock (CacheGate)
		{
			if (RidesByPlan.TryGetValue(planId, out IReadOnlyList<FollowedRide>? cached)) return cached;
		}

		IReadOnlyList<FollowedRide> rides = ParseRides(planId);

		lock (CacheGate)
		{
			RidesByPlan[planId] = rides;
		}

		return rides;
	}

	private static List<FollowedRide> ParseRides(string planId)
	{
		try
		{
			if (Store.Get(planId) is not JsonArray rides) return [];

			List<FollowedRide> result = [];

			foreach (JsonNode? node in rides)
			{
				if (node is not JsonObject item
					|| item["Line"]?.GetValue<string>() is not { Length: > 0 } line
					|| item["StopId"]?.GetValue<string>() is not { Length: > 0 } stopId)
				{
					continue;
				}

				result.Add(
					new FollowedRide(
						line,
						(TransitMode)(item["Mode"]?.GetValue<int>() ?? 0),
						item["Destination"]?.GetValue<string>(),
						Parse(item["Departure"]),
						Parse(item["Arrival"]),
						new Station
						{
							Id = stopId,
							ProviderId = item["ProviderId"]?.GetValue<string>() ?? string.Empty,
							Name = item["StopName"]?.GetValue<string>() ?? string.Empty,
							Place = item["StopPlace"]?.GetValue<string>(),
							Latitude = item["Latitude"]?.GetValue<double>(),
							Longitude = item["Longitude"]?.GetValue<double>()
						},
						item["ToId"]?.GetValue<string>() is { Length: > 0 } toId
							? new Station
							{
								Id = toId,
								ProviderId = item["ProviderId"]?.GetValue<string>() ?? string.Empty,
								Name = item["ToName"]?.GetValue<string>() ?? string.Empty,
								Place = item["ToPlace"]?.GetValue<string>(),
								Latitude = item["ToLatitude"]?.GetValue<double>(),
								Longitude = item["ToLongitude"]?.GetValue<double>()
							}
							: null));
			}

			return result;
		}
		catch (Exception ex)
		{
			DiagnosticLog.Write($"Reading the rides of a followed journey failed: {ex.Message}");
			return [];
		}
	}

	public static bool Has(string planId) => Load(planId).Count > 0;

	/// <summary>Drops the rides of one journey that is no longer followed.</summary>
	public static void Forget(string planId) => Store.Forget(planId);

	private static string? Stamp(DateTimeOffset? time) => time?.ToString("O", CultureInfo.InvariantCulture);

	private static DateTimeOffset? Parse(JsonNode? node) =>
		node?.GetValue<string>() is { } text
		&& DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTimeOffset time)
			? time
			: null;
}
