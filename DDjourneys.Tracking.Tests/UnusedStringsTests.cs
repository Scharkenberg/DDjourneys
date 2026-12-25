using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using DDjourneys.Localization;

namespace DDjourneys.Tracking.Tests;

/// <summary>
/// Every string key is used somewhere: as <c>{localization:Tr Group.Key}</c> in XAML or as <c>.Key</c> in a file that
/// also names the key's group (other members share many key names).
/// A dead key is translated three more times for nothing; delete it from all four localization files.
/// The same scan runs in <c>tools/check.py</c>.
/// </summary>
public sealed partial class UnusedStringsTests
{
	[Fact]
	public void Every_string_key_is_used()
	{
		string root = RepoRoot();
		string[] sources = [.. Directory.EnumerateFiles(root, "*.*", SearchOption.AllDirectories)
			.Where(p => (p.EndsWith(".cs", StringComparison.Ordinal) || p.EndsWith(".xaml", StringComparison.Ordinal))
				&& !p.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
				&& !p.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
				&& !p.Contains($"{Path.DirectorySeparatorChar}Localization{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
				&& !p.Contains(".Tests", StringComparison.Ordinal)).Select(File.ReadAllText)];

		List<HashSet<string>> files = [.. sources.Select(text => Name().Matches(text).Select(m => m.Value).ToHashSet(StringComparer.Ordinal))];

		List<string> unused = [];
		foreach (PropertyInfo group in typeof(IUiStrings).GetProperties())
		{
			foreach (PropertyInfo key in group.PropertyType.GetProperties().Where(p => p.PropertyType == typeof(string)))
			{
				if (!files.Any(names => names.Contains(key.Name) && (names.Contains(group.Name) || names.Contains(group.PropertyType.Name))))
				{
					unused.Add($"{group.Name}.{key.Name}");
				}
			}
		}

		Assert.True(unused.Count == 0, "Unused strings: " + string.Join(", ", unused));
	}

	private static string RepoRoot([CallerFilePath] string path = "") =>
		Path.GetDirectoryName(Path.GetDirectoryName(path))!;

	[GeneratedRegex(@"\b[A-Z]\w*")]
	private static partial Regex Name();
}
