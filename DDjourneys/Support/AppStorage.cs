using DDjourneys.Core.Diagnostics;
using DDjourneys.Core.Storage;

namespace DDjourneys.Support;

/// <summary>
/// Lists and other text that can grow, by key: in the preferences, on Windows in a file each. A setting holds 8 KB there and
/// refuses more, so the searched connections were no longer kept from about the fifteenth on.
/// </summary>
internal static class LongText
{
#if WINDOWS
	private static string PathOf(string key) => Path.Combine(FileSystem.AppDataDirectory, "lists", Uri.EscapeDataString(key) + ".json");

	/// <summary>The file, else the setting an earlier version kept.</summary>
	public static string? Get(string key) =>
		File.Exists(PathOf(key)) ? File.ReadAllText(PathOf(key)) : Preferences.Default.Get<string?>(key, null);

	/// <summary>Written aside and moved over: a write that is cut off never replaces a good file.</summary>
	public static void Set(string key, string value)
	{
		string path = PathOf(key);

		Directory.CreateDirectory(Path.GetDirectoryName(path)!);
		File.WriteAllText(path + ".part", value);
		File.Move(path + ".part", path, overwrite: true);
		Preferences.Default.Remove(key);
	}

	public static void Remove(string key)
	{
		File.Delete(PathOf(key));
		Preferences.Default.Remove(key);
	}
#else
	public static string? Get(string key) => Preferences.Default.Get<string?>(key, null);

	public static void Set(string key, string value) => Preferences.Default.Set(key, value);

	public static void Remove(string key) => Preferences.Default.Remove(key);
#endif
}

/// <summary>The device as the key-value store of <see cref="StorageMigrator"/> and <see cref="PlaceStore"/>.</summary>
public sealed class DeviceKeyValueStore : IKeyValueStore
{
	public string? Get(string key) => LongText.Get(key);

	public void Set(string key, string value) => LongText.Set(key, value);

	public void Remove(string key) => LongText.Remove(key);
}

/// <summary>
/// Everything the app keeps on the device is versioned (<c>storage.version</c>) and brought up to date once
/// at the start, before anything reads it, so an update never strands the user's settings, places or tracking
/// state:
/// <list type="bullet">
/// <item>1: appearance settings of the first releases (single "themeId") become mode, colour set and pure black.</item>
/// <item>2: place lists (recents, favourites, searched connections) become the versioned list format; unreadable
/// entries are dropped one by one, an unreadable list is set aside.</item>
/// </list>
/// Journeys and plans of the tracking service live on the service (the account token is kept by
/// <c>SchutzengelTokenStore</c>, with a fallback copy), so there is nothing to convert for them locally.
/// </summary>
public static class AppStorage
{
	public static IReadOnlyList<StorageMigration> Migrations { get; } =
	(List<StorageMigration>)
	[
		new(
			1,
			"appearance",
			_ => new AppSettings().MigrateAppearance()),
		new(2, "place lists", store => new PlaceStore(store).Normalize())];

	/// <summary>Runs the pending migrations; never throws.</summary>
	public static void Upgrade()
	{
		try
		{
			IReadOnlyList<string> ran = new StorageMigrator(new DeviceKeyValueStore(), Migrations).Run();

			if (ran.Count > 0)
			{
				DiagnosticLog.Write($"Storage upgraded: {string.Join(", ", ran)}");
			}
		}
		catch (Exception ex) { DiagnosticLog.Write($"Storage upgrade skipped: {ex.Message}"); }
	}
}
