using DDjourneys.Core.Widgets;

namespace DDjourneys.Support.Widgets;

/// <summary>
/// What is kept per widget: its settings, the last snapshot and when it was fetched. The id is the system's own: a number
/// on Android, a GUID on Windows.
/// </summary>
internal static class WidgetStore
{
	private static string Key(object id, string part) => $"widget.{id}.{part}";

	public static WidgetConfig? LoadConfig(object id) => WidgetConfig.FromJson(Preferences.Default.Get(Key(id, "config"), string.Empty));

	public static void SaveConfig(object id, WidgetConfig config) => Preferences.Default.Set(Key(id, "config"), config.ToJson());

	public static WidgetSnapshot? LoadSnapshot(object id) => WidgetSnapshot.FromJson(Preferences.Default.Get(Key(id, "snapshot"), string.Empty));

	/// <summary>Keeps the snapshot and notes when it was fetched (a failed attempt is not noted).</summary>
	public static void SaveSnapshot(object id, WidgetSnapshot snapshot)
	{
		Preferences.Default.Set(Key(id, "snapshot"), snapshot.ToJson());
		Preferences.Default.Set(Key(id, "fetched"), DateTimeOffset.UtcNow.ToUnixTimeSeconds());
	}

#if ANDROID
	/// <summary>When the snapshot was last fetched from the network.</summary>
	public static DateTimeOffset? LastFetched(object id) =>
		Preferences.Default.Get(Key(id, "fetched"), 0L) is > 0 and var seconds ? DateTimeOffset.FromUnixTimeSeconds(seconds) : null;
#endif

	/// <summary>Forgets the data, not the settings: after a change of settings the old rows are about something else.</summary>
	public static void ClearSnapshot(object id)
	{
		Preferences.Default.Remove(Key(id, "snapshot"));
		Preferences.Default.Remove(Key(id, "fetched"));
	}

	public static void Remove(object id)
	{
		Preferences.Default.Remove(Key(id, "config"));
		ClearSnapshot(id);
	}
}
