using DDjourneys.Core.Diagnostics;
using DDjourneys.Core.Models;
using DDjourneys.Core.Storage;
using Location = DDjourneys.Core.Models.Location;

namespace DDjourneys.Support;

/// <summary>
/// The ends of the followed journeys, kept on the device (key <c>tracking.endpoints</c>): the recovery search of
/// a missed connection replans from them. Written when a journey is followed, dropped when it is forgotten.
/// The list itself is <see cref="FollowedEndpointList"/> (pure, unit-tested); this is only the storage access.
/// </summary>
public static class FollowedEndpoints
{
	private const string Key = "tracking.endpoints";

	/// <summary>Following and forgetting happen on different threads, and each writes the whole list.</summary>
	private static readonly Lock Gate = new();

	/// <summary>
	/// Keeps the ends of one plan, with the stopovers a new search from it still has to go through and the
	/// destination of the whole journey (null: the plan's own end). <paramref name="passedAfter"/>: see <see cref="FollowedEndpoint"/>.
	/// </summary>
	public static void Save(string planId, Location? from, Location? to, IReadOnlyList<Stopover> ahead, Location? goal, int? passedAfter)
	{
		if (from is null && to is null) return;

		try
		{
			lock (Gate)
			{
				IReadOnlyList<FollowedEndpoint> all = FollowedEndpointList.Without(Load(), planId);

				Preferences.Default.Set(
					Key,
					FollowedEndpointList.Write(
						(List<FollowedEndpoint>)[.. all, new FollowedEndpoint(planId, from, to, Ahead: ahead.Count > 0 ? ahead : null, Goal: goal, PassedAfter: passedAfter)]));
			}
		}
		catch (Exception ex)
		{
			DiagnosticLog.Write($"Remembering the ends of a followed journey failed: {ex.Message}");
		}
	}

	public static FollowedEndpoint? Find(string planId) =>
		Load().FirstOrDefault(endpoint => string.Equals(endpoint.PlanId, planId, StringComparison.Ordinal));

	/// <summary>Drops the entry of a journey that is no longer followed.</summary>
	public static void Forget(string planId)
	{
		try
		{
			lock (Gate)
			{
				IReadOnlyList<FollowedEndpoint> all = Load();

				if (all.All(endpoint => !string.Equals(endpoint.PlanId, planId, StringComparison.Ordinal))) return;

				Preferences.Default.Set(Key, FollowedEndpointList.Write((List<FollowedEndpoint>)[.. FollowedEndpointList.Without(all, planId)]));
			}
		}
		catch (Exception ex)
		{
			DiagnosticLog.Write($"Dropping the ends of a followed journey failed: {ex.Message}");
		}
	}

	private static IReadOnlyList<FollowedEndpoint> Load()
	{
		try
		{
			return FollowedEndpointList.Parse(Preferences.Default.Get(Key, string.Empty));
		}
		catch (Exception ex)
		{
			DiagnosticLog.Write($"Reading the ends of followed journeys failed: {ex.Message}");

			return [];
		}
	}
}
