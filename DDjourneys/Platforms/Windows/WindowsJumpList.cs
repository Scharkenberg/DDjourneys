using DDjourneys.Localization;
using DDjourneys.Platforms.Windows.LiveJourney;
using DDjourneys.Support;
using JumpList = global::Windows.UI.StartScreen.JumpList;
using JumpListItem = global::Windows.UI.StartScreen.JumpListItem;
using JumpListSystemGroupKind = global::Windows.UI.StartScreen.JumpListSystemGroupKind;

namespace DDjourneys.Platforms.Windows;

/// <summary>
/// The jump list (right click on the taskbar icon): "take me home" and "departures from here". Each entry starts
/// the app with <c>shortcut=...</c>; a running instance receives it through the redirected activation
/// (see <see cref="WindowsContractActivation"/>).
/// </summary>
internal static class WindowsJumpList
{
	private const string SignatureKey = "jumplist.signature";

	/// <summary>Looks now and with every change of the language.</summary>
	public static void Attach()
	{
		LocalizationService.Current.PropertyChanged += OnLanguageChanged;
		_ = UpdateAsync();
	}

	private static void OnLanguageChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
	{
		if (string.IsNullOrEmpty(e.PropertyName)) _ = UpdateAsync();
	}

	private static async Task UpdateAsync()
	{
		try
		{
			if (!JumpList.IsSupported()) return;

			ExtrasStrings strings = LocalizationService.Current.CurrentStrings.Extras;

			// Windows keeps the list: written only when the labels or the app changed.
			string signature = $"{AppInfo.Current.VersionString}|{strings.ShortcutHome}|{strings.ShortcutDepartures}";

			if (Preferences.Default.Get(SignatureKey, string.Empty) == signature) return;

			JumpList list = await JumpList.LoadCurrentAsync();

			list.SystemGroupKind = JumpListSystemGroupKind.None;
			list.Items.Clear();

			list.Items.Add(Entry(AppShortcut.Home, strings.ShortcutHome));
			list.Items.Add(Entry(AppShortcut.DeparturesHere, strings.ShortcutDepartures));

			await list.SaveAsync();

			Preferences.Default.Set(SignatureKey, signature);
		}
		catch (Exception ex)
		{
			WindowsTrace.Write("Updating the jump list failed", ex);
		}
	}

	private static JumpListItem Entry(AppShortcut shortcut, string label)
	{
		JumpListItem item = JumpListItem.CreateWithArguments(AppShortcuts.ArgumentsFor(shortcut), label);

		// An empty group name puts the entry under "Tasks".
		item.GroupName = string.Empty;

		return item;
	}
}
