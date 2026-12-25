using DDjourneys.Core.Models;
using DDjourneys.Core.Services;
using DDjourneys.Core.Tracking;
using Location = DDjourneys.Core.Models.Location;

namespace DDjourneys.Support;

/// <summary>
/// Following a journey, for every place that offers the bell (journey page, results list): the plan at the
/// service plus what the device keeps for it (rides for the map, ends for the recovery search).
/// </summary>
internal static class JourneyFollowing
{
	/// <summary>The journeys that are followed for this one: its parts when it was joined, else itself.</summary>
	public static IReadOnlyList<Journey> PiecesOf(Journey journey) =>
		journey.Parts is { Count: > 1 } parts ? parts : (List<Journey>)[journey];

	/// <summary>The plans of everything followed for the journey.</summary>
	public static List<string> PlanIds(IJourneyTracker tracker, Journey journey) =>
		[.. PiecesOf(journey).Select(piece => tracker.Find(piece)?.PlanId).OfType<string>().Distinct()];

	public static async Task FollowAsync(IJourneyTracker tracker, Journey journey, JourneyQuery? query, string? replaces = null)
	{
		WatchedJourney watched = await tracker.FollowAsync(journey, replaces, default);

		// A journey joined at its stopovers is followed as one plan per part, each from one place to the next.
		IReadOnlyList<Journey> pieces = PiecesOf(journey);

		Location?[] places = [query?.From, .. journey.Stays.Select(stay => stay.Stop.Place), query?.To];

		// What a new search still has to go through when a plan breaks: every stopover from the end of its own part on.
		Stopover[] asked = query is null ? [] : [.. ViaRouting.Normalize(query).Stopovers];

		for (int index = 0; index < pieces.Count; index++)
		{
			WatchedJourney? plan = index == 0 ? watched : tracker.Find(pieces[index]);

			if (plan is null) continue;

			// The followed journey's map (and its vehicles) needs the rides with their boarding stops.
			FollowedRides.Save(plan.PlanId, pieces[index]);

			// A missed connection is recovered from these ends; the notification's search needs them.
			FollowedEndpoints.Save(plan.PlanId, places[index], places[index + 1],
				pieces.Count == 1 ? asked : [.. journey.Stays.Skip(index).Select(stay => stay.Stop)], query?.To,
				pieces.Count == 1 && asked is [{ } only] ? ViaRouting.RidesTo(journey, only.Place) : null);
		}
	}

	public static async Task StopAsync(IJourneyTracker tracker, Journey journey)
	{
		foreach (string planId in PlanIds(tracker, journey))
		{
			await tracker.DeleteAsync(planId);
		}
	}
}
