using System.Text.RegularExpressions;
using DDjourneys.Core.Models;

namespace DDjourneys.Core.Services;

/// <summary>One line the index knows, and where the app last saw it.</summary>
public sealed record IndexedLine(string Name, TransitMode Mode, Station SeenAt);

/// <summary>
/// The lines the app has seen on the boards and stop lines it loaded, per provider: the candidates of the place search's
/// line rows. In memory only and never a request of its own.
/// </summary>
public sealed partial class LineIndex
{
	private readonly Lock _gate = new();
	private readonly Dictionary<string, Dictionary<string, IndexedLine>> _lines = new(StringComparer.OrdinalIgnoreCase);

	/// <summary>Remembers a line of a provider and the stop it was last seen at.</summary>
	public void Remember(string providerId, TransitLine line, Station seenAt)
	{
		if (string.IsNullOrWhiteSpace(line.Name)) return;

		string key = BoardFilter.LineKey(line.Name);

		lock (_gate)
		{
			if (!_lines.TryGetValue(providerId, out Dictionary<string, IndexedLine>? bucket)) _lines[providerId] = bucket = [];

			// The name first seen stays the shown one; a mode that was unknown may still become known.
			bucket[key] = bucket.TryGetValue(key, out IndexedLine? seen)
				? seen with { Mode = line.Mode != TransitMode.Unknown ? line.Mode : seen.Mode, SeenAt = seenAt }
				: new IndexedLine(line.Name.Trim(), line.Mode, seenAt);
		}
	}

	/// <summary>
	/// The provider's lines whose name matches the query, best first (the exact name, then the shortest
	/// that begin with it), at most <paramref name="limit"/>.
	/// </summary>
	public IReadOnlyList<IndexedLine> Search(string providerId, string query, int limit = 4)
	{
		if (string.IsNullOrWhiteSpace(query)) return [];

		string key = BoardFilter.LineKey(query);

		lock (_gate)
		{
			if (!_lines.TryGetValue(providerId, out Dictionary<string, IndexedLine>? bucket)) return [];

			return
				[.. bucket.Where(entry => entry.Key.StartsWith(key, StringComparison.Ordinal))
					.OrderBy(entry => entry.Key.Length).ThenBy(entry => entry.Key, StringComparer.Ordinal).Take(limit)
					.Select(entry => entry.Value)];
		}
	}

	/// <summary>
	/// A query that names a line rather than a place: "11", "85", "S1", "S 1", "RE01".
	/// </summary>
	public static bool IsLineQuery(string text)
	{
		if (string.IsNullOrWhiteSpace(text)) return false;

		string compact = text.Trim().Replace(" ", string.Empty, StringComparison.Ordinal);

		return compact.Length is >= 1 and <= 6 && LinePattern().IsMatch(compact);
	}

	/// <summary>
	/// The line names in what someone typed, without repeats. Commas, semicolons and spaces separate the names, but a name
	/// written with a space stays one: letters followed by a number ("S 1", "RE 50") are that line, not a line "S" and a line "1".
	/// </summary>
	public static IReadOnlyList<string> NamesIn(string text)
	{
		List<string> names = [];

		foreach (string part in text.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
		{
			string[] words = part.Split(' ', StringSplitOptions.RemoveEmptyEntries);

			for (int i = 0; i < words.Length; i++)
			{
				if (i + 1 < words.Length
					&& words[i].Length <= 3
					&& words[i].All(char.IsLetter)
					&& char.IsDigit(words[i + 1][0]))
				{
					names.Add($"{words[i]} {words[i + 1]}");
					i++;
				}
				else
				{
					names.Add(words[i]);
				}
			}
		}

		return [.. names.Distinct(StringComparer.OrdinalIgnoreCase)];
	}

	[GeneratedRegex(@"^[A-Za-z]{0,3}[0-9]{1,4}[A-Za-z]?$")]
	private static partial Regex LinePattern();
}
