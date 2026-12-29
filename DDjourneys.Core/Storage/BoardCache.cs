using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using DDjourneys.Core.Models;
using DDjourneys.Core.Serialization;

namespace DDjourneys.Core.Storage;

/// <summary>
/// The last departures of one stop: what the departures page shows when the fetch fails (offline). Only boards asked
/// for "now" are stored.
/// </summary>
public sealed record CachedBoard(string ProviderId, string StopId, bool IsArrival, DateTimeOffset Fetched,
	IReadOnlyList<Departure> Departures);

/// <summary>
/// The last boards as a stored list, the newest first: one entry per provider, stop and board mode. A departure is
/// stored as the board shows it, without <c>ProviderData</c>: that is asked for again when the run is opened.
/// </summary>
public static class BoardCacheList
{
	public const int Capacity = 30;

	public static IReadOnlyList<CachedBoard> Parse(string? json) => StoredJson.Read(json, ReadEntry).Items;

	public static string Write(IReadOnlyList<CachedBoard> boards) => StoredJson.Write(boards, ToNode);

	/// <summary>The list with this board in front, its older version gone, and at most <see cref="Capacity"/> boards.</summary>
	public static IReadOnlyList<CachedBoard> Touch(IReadOnlyList<CachedBoard> boards, CachedBoard board) =>
		[board, .. boards.Where(kept => !Matches(kept, board.ProviderId, board.StopId, board.IsArrival)).Take(Capacity - 1)];

	/// <summary>The board of this stop for this provider and board mode; reading does not change the order.</summary>
	public static CachedBoard? Find(IReadOnlyList<CachedBoard> boards, string providerId, string stopId,
		bool isArrival) => boards.FirstOrDefault(board => Matches(board, providerId, stopId, isArrival));

	private static bool Matches(CachedBoard board, string providerId, string stopId, bool isArrival) =>
		board.IsArrival == isArrival
		&& string.Equals(board.ProviderId, providerId, StringComparison.Ordinal)
		&& string.Equals(board.StopId, stopId, StringComparison.Ordinal);

	private static JsonNode? ToNode(CachedBoard board)
	{
		var departures = new JsonArray();

		foreach (Departure departure in board.Departures)
		{
			// As a JsonNode: Add<JsonObject> would pick the generic overload (JsonValue.Create<T>, a trim hole, IL2026).
			departures.Add((JsonNode)DepartureNode(departure));
		}

		return
			new JsonObject
			{
				["ProviderId"] = board.ProviderId,
				["StopId"] = board.StopId,
				["IsArrival"] = board.IsArrival,
				["Fetched"] = board.Fetched.ToString("O", CultureInfo.InvariantCulture),
				["Departures"] = departures
			};
	}

	private static CachedBoard? ReadEntry(JsonElement element)
	{
		if (element.ValueKind != JsonValueKind.Object
			|| StoredJson.String(element, "ProviderId") is not { Length: > 0 } providerId
			|| StoredJson.String(element, "StopId") is not { Length: > 0 } stopId)
		{
			return null;
		}

		List<Departure> departures = [];

		if (StoredJson.TryGet(element, "Departures", out JsonElement array)
			&& array.ValueKind == JsonValueKind.Array)
		{
			foreach (JsonElement item in array.EnumerateArray())
			{
				if (ReadDeparture(item) is { } departure)
				{
					departures.Add(departure);
				}
			}
		}

		return
			new CachedBoard(
				providerId,
				stopId,
				StoredJson.Flag(element, "IsArrival"),
				StoredJson.Time(element, "Fetched") ?? default,
				departures);
	}

	private static JsonObject DepartureNode(Departure departure) =>
		new JsonObject
		{
			["Id"] = departure.Id,
			["StopId"] = departure.StopId,
			["Line"] =
				new JsonObject
				{
					["Name"] = departure.Line.Name,
					["Mode"] = departure.Line.Mode.ToString(),
					["Destination"] = departure.Line.Destination
				},
			["Scheduled"] = departure.Scheduled.ToString("O", CultureInfo.InvariantCulture),
			["Realtime"] = departure.Realtime?.ToString("O", CultureInfo.InvariantCulture),
			["IsArrival"] = departure.IsArrival,
			["Platform"] = departure.Platform,
			["PlatformKind"] = (int)departure.PlatformKind,
			["State"] = (int)departure.State,
			["Occupancy"] = (int)departure.Occupancy,
			["RouteChanges"] = Wire.Array(departure.RouteChangeIds.Select(id => (JsonNode?)id))
		};

	private static Departure? ReadDeparture(JsonElement element)
	{
		if (element.ValueKind != JsonValueKind.Object
			|| StoredJson.String(element, "Id") is not { Length: > 0 } id)
		{
			return null;
		}

		// Without a scheduled time a departure says nothing worth showing offline.
		if (StoredJson.Time(element, "Scheduled") is not { } scheduled) return null;

		TransitLine line =
			StoredJson.TryGet(element, "Line", out JsonElement lineNode) && lineNode.ValueKind == JsonValueKind.Object
				? new TransitLine
				{
					Name = StoredJson.String(lineNode, "Name") ?? string.Empty,
					Mode = Enum.TryParse(StoredJson.String(lineNode, "Mode"), out TransitMode mode) ? mode : TransitMode.Unknown,
					Destination = StoredJson.String(lineNode, "Destination")
				}
				: new TransitLine { Name = string.Empty, Mode = TransitMode.Unknown };

		return
			new Departure
			{
				Id = id,
				StopId = StoredJson.String(element, "StopId") ?? string.Empty,
				Line = line,
				Scheduled = scheduled,
				Realtime = StoredJson.Time(element, "Realtime"),
				IsArrival = StoredJson.Flag(element, "IsArrival"),
				Platform = StoredJson.String(element, "Platform"),
				PlatformKind = (PlatformKind)(int)(StoredJson.Number(element, "PlatformKind") ?? 0),
				State = (DepartureState)(int)(StoredJson.Number(element, "State") ?? 0),
				Occupancy = (OccupancyLevel)(int)(StoredJson.Number(element, "Occupancy") ?? 0),
				RouteChangeIds = ReadChanges(element)
			};
	}

	private static IReadOnlyList<string> ReadChanges(JsonElement element)
	{
		if (!StoredJson.TryGet(element, "RouteChanges", out JsonElement array)
			|| array.ValueKind != JsonValueKind.Array)
		{
			return [];
		}

		return
			[.. array.EnumerateArray()
				.Select(item => item.ValueKind == JsonValueKind.String ? item.GetString() : null)
				.OfType<string>()];
	}
}
