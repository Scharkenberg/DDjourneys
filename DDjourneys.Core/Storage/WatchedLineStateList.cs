using System.Text.Json;
using System.Text.Json.Nodes;

namespace DDjourneys.Core.Storage;

/// <summary>
/// What the last check found for one watched line (<see cref="Services.LineDisruptions"/>), so the next one can tell a
/// change. <paramref name="Line"/> is the <see cref="Services.BoardFilter.LineKey"/> of the name.
/// </summary>
public sealed record WatchedLineState(string ProviderId, string Line, string Fingerprint);

/// <summary>These states as a stored list. Losing it costs one "changed" notification at most.</summary>
public static class WatchedLineStateList
{
	public static IReadOnlyList<WatchedLineState> Parse(string? json) => StoredJson.Read(json, ReadEntry).Items;

	public static string Write(IReadOnlyList<WatchedLineState> states) => StoredJson.Write(states, ToNode);

	private static JsonNode? ToNode(WatchedLineState state) =>
		new JsonObject
		{
			["ProviderId"] = state.ProviderId,
			["Line"] = state.Line,
			["Fingerprint"] = state.Fingerprint
		};

	private static WatchedLineState? ReadEntry(JsonElement element)
	{
		if (element.ValueKind != JsonValueKind.Object
			|| StoredJson.String(element, "ProviderId") is not { Length: > 0 } providerId
			|| StoredJson.String(element, "Line") is not { Length: > 0 } line)
		{
			return null;
		}

		return new WatchedLineState(providerId, line, StoredJson.String(element, "Fingerprint") ?? string.Empty);
	}
}
