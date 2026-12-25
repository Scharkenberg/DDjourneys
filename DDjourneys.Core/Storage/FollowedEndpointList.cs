using System.Text.Json;
using System.Text.Json.Nodes;
using DDjourneys.Core.Models;

namespace DDjourneys.Core.Storage;

/// <summary>
/// The ends of one followed journey: where it started and where it was going. A journey joined at its stopovers is
/// followed as one plan per part, so each plan also keeps what still lies ahead of it: the stopovers not yet
/// reached, with their stays (<paramref name="Ahead"/>), and the destination of the whole journey
/// (<paramref name="Goal"/>). <paramref name="Via"/> is the single stop-over of entries written before that.
/// <paramref name="PassedAfter"/>: a plan that itself goes through its (only) stopover has it behind after that many rides.
/// </summary>
public sealed record FollowedEndpoint(string PlanId, Location? From, Location? To, Location? Via = null,
	IReadOnlyList<Stopover>? Ahead = null, Location? Goal = null, int? PassedAfter = null)
{
	/// <summary>The stopovers a new search must still go through once <paramref name="rides"/> rides of the plan are done.</summary>
	public IReadOnlyList<Stopover> StopoversAfter(int rides) =>
		PassedAfter <= rides ? [] : Ahead ?? (Via is { } via ? [new Stopover(via)] : []);

	/// <summary>Where the whole journey was going.</summary>
	public Location? Destination => Goal ?? To;
}

/// <summary>
/// The endpoints of followed journeys as a stored list (versioned envelope, one entry per plan id): what a
/// recovery search needs after a missed connection. Reading is entry by entry like every stored list, so one
/// entry that does not fit costs that entry, never the whole list.
/// </summary>
public static class FollowedEndpointList
{
	public static IReadOnlyList<FollowedEndpoint> Parse(string? json)
	{
		StoredRead<FollowedEndpoint> read = StoredJson.Read(json, ReadEntry);

		return read.Items;
	}

	public static string Write(IReadOnlyList<FollowedEndpoint> endpoints) =>
		StoredJson.Write(endpoints, ToNode);

	/// <summary>The list without the entry of this plan (the same list when it had none).</summary>
	public static IReadOnlyList<FollowedEndpoint> Without(IReadOnlyList<FollowedEndpoint> endpoints,
		string planId) =>
		[.. endpoints.Where(endpoint => !string.Equals(endpoint.PlanId, planId, StringComparison.Ordinal))];

	private static JsonNode? ToNode(FollowedEndpoint endpoint)
	{
		var node = new JsonObject { ["PlanId"] = endpoint.PlanId };

		if (endpoint.From is { } from)
		{
			node["From"] = LocationJson.ToNode(from);
		}

		if (endpoint.To is { } to)
		{
			node["To"] = LocationJson.ToNode(to);
		}

		if (endpoint.Via is { } via)
		{
			node["Via"] = LocationJson.ToNode(via);
		}

		if (endpoint.Ahead is { Count: > 0 } ahead)
		{
			var stops = new JsonArray();

			foreach (Stopover stop in ahead)
			{
				JsonNode place = LocationJson.ToNode(stop.Place)!;
				place["Minutes"] = stop.Minutes;
				stops.Add(place);
			}

			node["Ahead"] = stops;
		}

		if (endpoint.PassedAfter is { } passed)
		{
			node["PassedAfter"] = passed;
		}

		if (endpoint.Goal is { } goal)
		{
			node["Goal"] = LocationJson.ToNode(goal);
		}

		return node;
	}

	private static FollowedEndpoint? ReadEntry(JsonElement element)
	{
		if (element.ValueKind != JsonValueKind.Object
			|| StoredJson.String(element, "PlanId") is not { Length: > 0 } planId)
		{
			return null;
		}

		Location? from = LocationJson.FromElement(Property(element, "From"));
		Location? to = LocationJson.FromElement(Property(element, "To"));
		Location? via = LocationJson.FromElement(Property(element, "Via"));

		List<Stopover>? ahead = null;

		if (Property(element, "Ahead") is { ValueKind: JsonValueKind.Array } stops)
		{
			foreach (JsonElement stop in stops.EnumerateArray())
			{
				if (LocationJson.FromElement(stop) is { } place)
				{
					(ahead ??= []).Add(new Stopover(place, Math.Max(1, (int)(StoredJson.Number(stop, "Minutes") ?? 1))));
				}
			}
		}

		// An entry without any end says nothing (the writer never writes one; a foreign or older one is skipped).
		return from is null && to is null && via is null
			? null
			: new FollowedEndpoint(planId, from, to, via, ahead, LocationJson.FromElement(Property(element, "Goal")),
				(int?)StoredJson.Number(element, "PassedAfter"));
	}

	private static JsonElement Property(JsonElement element, string name) =>
		element.TryGetProperty(name, out JsonElement property) ? property : default;
}
