using System.Text.Json.Nodes;
using DDjourneys.Core.Diagnostics;

namespace DDjourneys.Support;

/// <summary>
/// What the device keeps per followed journey: one JSON object in the preferences, keyed by plan id, written when a
/// journey is followed and dropped when it no longer is. One read-change-write at a time (the planner saves on the UI
/// thread, the tracker forgets on its own). JSON by hand (no reflection).
/// </summary>
/// <param name="key">The preferences key.</param>
/// <param name="what">What is kept, for the log ("rides").</param>
/// <param name="changed">Called with the plan whose entry changed (inside the lock).</param>
public sealed class PlanStore(string key, string what, Action<string>? changed = null)
{
	private readonly Lock _gate = new();

	public JsonNode? Get(string planId)
	{
		try
		{
			return Read()[planId];
		}
		catch (Exception ex)
		{
			DiagnosticLog.Write($"Reading the {what} of a followed journey failed: {ex.Message}");
			return null;
		}
	}

	/// <summary>Keeps <paramref name="value"/> for the plan; null drops the plan's entry.</summary>
	public void Set(string planId, JsonNode? value) =>
		Change(
			"Remembering",
			all =>
			{
				if (value is null)
				{
					return all.Remove(planId);
				}

				all[planId] = value;
				return true;
			},
			planId);

	/// <summary>Drops the entry of a journey that is no longer followed (the store would only ever grow).</summary>
	public void Forget(string planId) => Change("Dropping", all => all.Remove(planId), planId);

	private void Change(string doing, Func<JsonObject, bool> change, string planId)
	{
		lock (_gate)
		{
			try
			{
				JsonObject all = Read();

				if (change(all))
				{
					Preferences.Default.Set(key, all.ToJsonString());
					changed?.Invoke(planId);
				}
			}
			catch (Exception ex)
			{
				DiagnosticLog.Write($"{doing} the {what} of a followed journey failed: {ex.Message}");
			}
		}
	}

	private JsonObject Read() =>
		Preferences.Default.Get(key, string.Empty) is { Length: > 0 } text && JsonNode.Parse(text) is JsonObject root ? root : [];
}
