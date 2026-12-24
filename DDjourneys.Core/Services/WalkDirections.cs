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

/// <summary>
/// Turn-by-turn directions for a walk between two points, from the VVO's public journey planner server. It needs the
/// two ends only, so it serves the walks of every provider.
/// </summary>
public sealed partial class WalkDirections(ApiClient apiClient)
{
	private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

	private readonly TtlCache<IReadOnlyList<WalkStep>> _walks = new(TimeSpan.FromHours(1));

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

	/// <summary>The steps of the walk; empty when the server knows none. A failed request throws.</summary>
	public async Task<IReadOnlyList<WalkStep>> GetAsync(double fromLatitude, double fromLongitude, double toLatitude,
		double toLongitude, string language, CancellationToken cancellationToken = default)
	{
		string query = Query(fromLatitude, fromLongitude, toLatitude, toLongitude, language);

		return await _walks.GetOrFetchAsync(
			query,
			async () => Parse(
				await apiClient.GetAsync($"{InterfaceSchemas.VvoEfaUrl}?{query}", Timeout, cancellationToken).ConfigureAwait(false)),
			steps => steps.Count > 0).ConfigureAwait(false);
	}

	/// <summary>The path of the one journey that is nothing but a footpath; straight stretches of one way are one step.</summary>
	public static IReadOnlyList<WalkStep> Parse(string json)
	{
		JsonArray? path = null;

		try
		{
			path = (JsonNode.Parse(json)?["journeys"] as JsonArray)?
				.Select(journey => journey?["legs"] as JsonArray)
				.Where(legs => legs is { Count: 1 } && Number(legs[0]?["transportation"]?["product"]?["class"]) is 99 or 100)
				.Select(legs => legs![0]?["pathDescriptions"] as JsonArray)
				.FirstOrDefault(found => found is { Count: > 0 });
		}
		catch (Exception ex) when (ex is JsonException or InvalidOperationException)
		{
			DiagnosticLog.Write($"[Walk] the answer cannot be read: {ex.Message}");
		}

		List<WalkStep> steps = [];

		foreach (JsonNode? part in path ?? [])
		{
			int meters = Number(part?["distance"]);

			if (meters <= 0) continue;

			WalkTurn turn = TurnOf(Text(part?["turnDirection"]));
			string name = RoadNumberRx().Replace(Text(part?["name"]), string.Empty).Trim();

			if (turn == WalkTurn.Straight && steps.Count > 0 && (name.Length == 0 || name == steps[^1].Name))
			{
				steps[^1] = steps[^1] with { Meters = steps[^1].Meters + meters };
			}
			else
			{
				steps.Add(new WalkStep(turn, name, meters));
			}
		}

		return steps;
	}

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
