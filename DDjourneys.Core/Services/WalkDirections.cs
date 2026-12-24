using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using DDjourneys.Core.Api;
using DDjourneys.Core.Diagnostics;
using DDjourneys.Core.Models;

namespace DDjourneys.Core.Services;

public enum WalkTurn
{
	Straight = 0,
	SlightLeft,
	Left,
	SharpLeft,
	SlightRight,
	Right,
	SharpRight
}

/// <summary>One step of a walk: turn, then follow the way (its name, empty when the map has none) for so many metres.</summary>
public sealed record WalkStep(WalkTurn Turn, string Name, int Meters);

/// <summary>A described walk: its steps (none when the server knows no way) and how long it takes, when it says so.</summary>
public sealed record WalkPath(IReadOnlyList<WalkStep> Steps, TimeSpan? Duration = null)
{
	public int Meters => Steps.Sum(step => step.Meters);
}

/// <summary>
/// Turn-by-turn directions for a walk between two points, from the VVO's public journey planner server. It needs the
/// two ends only, so it serves the walks of every provider.
/// </summary>
public sealed partial class WalkDirections(ApiClient apiClient)
{
	private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

	/// <summary>Nobody follows a turn after a few steps: a shorter piece belongs to the one after it.</summary>
	private const int ShortestStep = 15;

	private const int MostSteps = 8;

	private readonly TtlCache<WalkPath> _walks = new(TimeSpan.FromHours(1));

	/// <summary>
	/// The request of one walk. Both walking options are needed: without them the server answers a walk that a vehicle
	/// can replace with the vehicle alone.
	/// </summary>
	/// <param name="language">"de" or "en": the words for ways without a name ("service road").</param>
	public static string Query(double fromLatitude, double fromLongitude, double toLatitude, double toLongitude, string language) =>
		"outputFormat=rapidJSON&coordOutputFormat=WGS84%5Bdd.ddddd%5D&locationServerActive=1"
		+ $"&type_origin=coord&name_origin={Point(fromLatitude, fromLongitude)}"
		+ $"&type_destination=coord&name_destination={Point(toLatitude, toLongitude)}"
		+ "&calcNumberOfTrips=1&itOptionsActive=1&trITMOTvalue100=60"
		+ $"&genC=0&genMaps=0&noElevationProfile=1&noElevationSummary=1&language={language}";

	/// <summary>The walk; without steps when the server knows none. A failed request throws.</summary>
	public async Task<WalkPath> GetAsync(double fromLatitude, double fromLongitude, double toLatitude,
		double toLongitude, string language, CancellationToken cancellationToken = default)
	{
		string query = Query(fromLatitude, fromLongitude, toLatitude, toLongitude, language);

		return await _walks.GetOrFetchAsync(
			query,
			async () => Parse(
				await apiClient.GetAsync($"{InterfaceSchemas.VvoEfaUrl}?{query}", Timeout, cancellationToken).ConfigureAwait(false)),
			walk => walk.Steps.Count > 0).ConfigureAwait(false);
	}

	/// <summary>
	/// The path of the one journey that is nothing but a footpath, as few steps as one can follow: straight stretches of
	/// one way are one step, and very short pieces are part of their neighbour. The metres always add up.
	/// </summary>
	public static WalkPath Parse(string json)
	{
		JsonNode? walk = null;

		try
		{
			walk = (JsonNode.Parse(json)?["journeys"] as JsonArray)?
				.Select(journey => journey?["legs"] as JsonArray)
				.Where(legs => legs is { Count: 1 } && Number(legs[0]?["transportation"]?["product"]?["class"]) is 99 or 100)
				.Select(legs => legs![0])
				.FirstOrDefault(leg => leg?["pathDescriptions"] is JsonArray { Count: > 0 });
		}
		catch (Exception ex) when (ex is JsonException or InvalidOperationException)
		{
			DiagnosticLog.Write($"[Walk] the answer cannot be read: {ex.Message}");
		}

		List<WalkStep> steps = [];

		foreach (JsonNode? part in walk?["pathDescriptions"] as JsonArray ?? [])
		{
			int meters = Number(part?["distance"]);

			if (meters <= 0) continue;

			steps.Add(new(TurnOf(Text(part?["turnDirection"])), RoadNumberRx().Replace(Text(part?["name"]), string.Empty).Trim(), meters));
			JoinStraight(steps, steps.Count - 1);
		}

		while (steps.Count > 1)
		{
			int i = steps.IndexOf(steps.MinBy(step => step.Meters)!);

			if (steps[i].Meters >= ShortestStep && steps.Count <= MostSteps) break;

			if (i == steps.Count - 1)
			{
				steps[i - 1] = steps[i - 1] with { Meters = steps[i - 1].Meters + steps[i].Meters };
				steps.RemoveAt(i);
			}
			else
			{
				// Both turns together: left and right again after three metres is straight on.
				(WalkStep piece, WalkStep next) = (steps[i], steps[i + 1]);

				steps[i] = new(Sum(piece.Turn, next.Turn), piece.Meters > next.Meters ? piece.Name : next.Name, piece.Meters + next.Meters);
				steps.RemoveAt(i + 1);
				JoinStraight(steps, i);
			}
		}

		int seconds = Number(walk?["duration"]);

		return new(steps, seconds > 0 ? TimeSpan.FromSeconds(seconds) : null);
	}

	/// <summary>Straight on along the same way (or one without a name) is no step of its own.</summary>
	private static void JoinStraight(List<WalkStep> steps, int i)
	{
		if (i == 0 || steps[i].Turn != WalkTurn.Straight || (steps[i].Name.Length > 0 && steps[i].Name != steps[i - 1].Name)) return;

		steps[i - 1] = steps[i - 1] with { Meters = steps[i - 1].Meters + steps[i].Meters };
		steps.RemoveAt(i);
	}

	private static WalkTurn Sum(WalkTurn first, WalkTurn second)
	{
		int degrees = Degrees(first) + Degrees(second);

		return (degrees > 180 ? degrees - 360 : degrees < -180 ? degrees + 360 : degrees) switch
		{
			-180 or -135 => WalkTurn.SharpLeft,
			-90 => WalkTurn.Left,
			-45 => WalkTurn.SlightLeft,
			45 => WalkTurn.SlightRight,
			90 => WalkTurn.Right,
			135 or 180 => WalkTurn.SharpRight,
			_ => WalkTurn.Straight
		};
	}

	private static int Degrees(WalkTurn turn) =>
		turn switch
		{
			WalkTurn.SharpLeft => -135,
			WalkTurn.Left => -90,
			WalkTurn.SlightLeft => -45,
			WalkTurn.SlightRight => 45,
			WalkTurn.Right => 90,
			WalkTurn.SharpRight => 135,
			_ => 0
		};

	private static WalkTurn TurnOf(string direction) =>
		direction switch
		{
			"SLIGHT_LEFT" => WalkTurn.SlightLeft,
			"LEFT" => WalkTurn.Left,
			"SHARP_LEFT" => WalkTurn.SharpLeft,
			"SLIGHT_RIGHT" => WalkTurn.SlightRight,
			"RIGHT" => WalkTurn.Right,
			"SHARP_RIGHT" => WalkTurn.SharpRight,
			_ => WalkTurn.Straight
		};

	private static string Text(JsonNode? node) =>
		node is JsonValue value && value.TryGetValue(out string? text) ? text ?? string.Empty : string.Empty;

	private static int Number(JsonNode? node) =>
		node is JsonValue value && value.TryGetValue(out double number) ? (int)Math.Round(number) : 0;

	private static string Point(double latitude, double longitude) =>
		string.Create(CultureInfo.InvariantCulture, $"{longitude:F5}:{latitude:F5}:WGS84%5Bdd.ddddd%5D");

	/// <summary>"Dölzschener Straße/K 6276": the road's administrative number says nothing to a walker.</summary>
	[GeneratedRegex(@"\s*/\s*[ABSK] ?\d+\b")]
	private static partial Regex RoadNumberRx();
}
