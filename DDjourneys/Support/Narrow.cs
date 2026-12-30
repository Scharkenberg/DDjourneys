using DDjourneys.Core.Theming;

namespace DDjourneys.Support;

/// <summary>
/// A pane or window narrower than an ordinary phone: 320 is the least (<see cref="DensityProfile.PaneWidth"/> in Compact, a
/// small phone turned sideways, Android's split screen). Nothing on a page asks for its width: the pane carries tokens of
/// its own, and everything in it that reads the shared ones (DynamicResource) fits itself. Spacing is Compact's whatever
/// the density, the large times and the line chips are smaller; touch targets and text stay as chosen.
/// </summary>
internal static class Narrow
{
	/// <summary>Up to here pages are laid out for this width; from here on for an ordinary phone.</summary>
	private const double Below = 360;

	/// <summary>From this width on days and date share one row (<see cref="Controls.WhenPicker"/> with a page's sides).</summary>
	private const double RowOfDays = 512;

	/// <summary>A window lower than this is a phone on its side (the tab bar's limit too).</summary>
	private const double LowWindow = 600;

	private static readonly BindableProperty IsOnProperty = BindableProperty.CreateAttached("IsOn", typeof(bool), typeof(Narrow), false);

	/// <summary>The window has little height, above all beside a keyboard.</summary>
	public static bool IsLow => Application.Current?.Windows is [{ Height: > 0 and < LowWindow }, ..];

	/// <summary>The spacing that holds at this width.</summary>
	public static DensityProfile Spacing(double width) => width < Below ? DensityProfile.Compact : Density.Profile;

	/// <summary>
	/// Puts the tokens of its width on a pane. Only what differs from the shared value is written, so a pane that is made
	/// for its place costs a few entries before it has native views; asked again after a change of text size or density.
	/// </summary>
	public static void Fit(VisualElement pane, double width)
	{
		FitHeight(pane, width);

		bool on = width < Below;

		if (!on && !(bool)pane.GetValue(IsOnProperty)) return;

		if (Application.Current?.Resources is not { } shared) return;

		pane.SetValue(IsOnProperty, on);

		foreach ((string key, object narrow) in Tokens())
		{
			if (!shared.TryGetValue(key, out object? common) || common is null) continue;

			object wanted = on ? narrow : common;
			bool own = pane.Resources.TryGetValue(key, out object? present);

			if (!own && wanted.Equals(common)) continue;

			if (!own || !wanted.Equals(present)) pane.Resources[key] = wanted;

			// Written once so that it reaches everything, then left to the shared value.
			if (wanted.Equals(common)) pane.Resources.Remove(key);
		}
	}

	/// <summary>
	/// A phone turned sideways: a page may stand there with less above its list (Tall), and beside another one the days go,
	/// the date field says them too. The window's height and not the page's, which changes with the keyboard; both
	/// platforms name it before the layout runs.
	/// </summary>
	private static void FitHeight(VisualElement pane, double width)
	{
		bool low = IsLow;

		Switch(pane, "Tall", !low);
		Switch(pane, "DayStrip", !low || width >= RowOfDays);
	}

	/// <summary>Written on the pane only while it differs from the shared value, true.</summary>
	private static void Switch(VisualElement pane, string key, bool on)
	{
		if (on != pane.Resources.ContainsKey(key)) return;

		pane.Resources[key] = on;
		if (on) pane.Resources.Remove(key);
	}

	private static readonly BindableProperty TallProperty = BindableProperty.CreateAttached("Tall", typeof(bool), typeof(Narrow), true,
		propertyChanged: (bindable, _, tall) => ((Action<bool>)bindable.GetValue(OnTallProperty))((bool)tall));

	private static readonly BindableProperty OnTallProperty = BindableProperty.CreateAttached("OnTall", typeof(Action<bool>), typeof(Narrow), null);

	/// <summary>Tells a page through a view of its body when its window gets low, and when it has its height again.</summary>
	public static void WhenLow(View view, Action<bool> low)
	{
		view.SetValue(OnTallProperty, (Action<bool>)(tall => low(!tall)));
		view.SetDynamicResource(TallProperty, "Tall");
	}

	private static IEnumerable<(string Key, object Value)> Tokens()
	{
		foreach ((string, object) token in Density.TokensOf(DensityProfile.Compact)) yield return token;

		// "14:30 (+12)" twice beside the duration on one card.
		double time = Math.Round(24 * Theme.TextFactor, 1);
		yield return ("FontTime", time);
		yield return ("FontHeadline", time);
		yield return ("ChipLineWidth", 58d);
		yield return ("ChipLineMax", 104d);
	}
}
