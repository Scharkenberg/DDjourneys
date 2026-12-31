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

	/// <summary>In a pane narrower than this "14:30 (+12)" twice beside the facts of a card needs the smaller time, else the delay fell under it.</summary>
	private const double BelowTimes = 384;

	/// <summary>From this width on days and date share one row (<see cref="Controls.WhenPicker"/> with a page's sides).</summary>
	private const double RowOfDays = 512;

	/// <summary>In a window lower than this the row of days pushed the planner's search button out of view.</summary>
	private const double HeightOfDays = 680;

	/// <summary>From here on (at the normal text size) there is room for a button beside the searched names.</summary>
	private const double Roomy = 440;

	/// <summary>A window lower than this is a phone on its side (the tab bar's limit too).</summary>
	private const double LowWindow = 600;

	/// <summary>The small part of a phone's split screen: under its title and tabs is room for three rows.</summary>
	private const double TinyWindow = 360;

	private static readonly BindableProperty IsOnProperty = BindableProperty.CreateAttached("IsOn", typeof(bool), typeof(Narrow), false);

	/// <summary>The window has little height, above all beside a keyboard.</summary>
	public static bool IsLow => WindowHeight < LowWindow;

	/// <summary>Infinite until the platform has named it.</summary>
	public static double WindowHeight => Application.Current?.Windows is [{ Height: > 0 and double height }, ..] ? height : double.PositiveInfinity;

	/// <summary>Infinite until the platform has named it.</summary>
	public static double WindowWidth => Application.Current?.Windows is [{ Width: > 0 and double width }, ..] ? width : double.PositiveInfinity;

	private static double TextScale => Math.Max(1, SystemAccessibility.TextScale * Theme.TextFactor);

	/// <summary>The spacing that holds at this width.</summary>
	public static DensityProfile Spacing(double width) => width < Below ? DensityProfile.Compact : Density.Profile;

	/// <summary>
	/// Puts the tokens of its width on a pane. Only what differs from the shared value is written, so a pane that is made
	/// for its place costs a few entries before it has native views; asked again after a change of text size or density.
	/// </summary>
	public static void Fit(VisualElement pane, double width)
	{
		FitHeight(pane, width);

		double text = TextScale;
		double room = width / text;
		// Large text in a narrow pane, or a split screen beside the camera (280 to use): what stands beside something
		// else goes below it (Stacks).
		bool stacked = room < (Format.IsLargeText ? 340 : 330);
		Write(pane, "Stacked", stacked, false);
		// The largest text on a phone: not even two short words stand beside each other.
		Write(pane, "Huge", room < 220, false);
		// A delay stands under its time there, but not every time has one: the two times of a card stay level.
		Write(pane, "TimesAt", stacked ? LayoutOptions.Start : LayoutOptions.Center, LayoutOptions.Center);
		// "21:48" in a line, in the wider digits of iOS too.
		double clock = (OperatingSystem.IsIOS() ? 49 : 44) * text;
		Write(pane, "TimeColumn", Math.Max(76, clock), 76d);
		Write(pane, "TimeColumnTight", Math.Max(66, clock), 66d);
		Write(pane, "Roomy", room >= Roomy, true);
		// "2 changes" stays on one line.
		double facts = room >= Roomy ? 176d : room >= 400 ? 140d : Math.Clamp(78 * text, stacked ? 78 : 112, 140);
#if IOS
		// The two times come first: what they leave is for the facts, at least the longest word of them.
		if (stacked && text > 1.3) facts = Math.Max(FactsWord * text, Math.Min(facts, width - CardFrame - 2 * TimeEms * SmallTime(width) * SystemAccessibility.TextScale));
#endif
		Write(pane, "FactsMax", facts, 176d);

		bool on = width < BelowTimes;

		if (!on && !(bool)pane.GetValue(IsOnProperty)) return;

		if (Application.Current?.Resources is not { } shared) return;

		pane.SetValue(IsOnProperty, on);

		foreach ((string key, object narrow) in Tokens(width))
		{
			if (!shared.TryGetValue(key, out object? common) || common is null) continue;

			object wanted = width < (key == "FontTime" ? BelowTimes : Below) ? narrow : common;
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
		Write(pane, "Tall", !IsLow, true);
		Write(pane, "Tiny", WindowHeight < TinyWindow, false);
		// Large text leaves as few rows as a low window.
		bool days = width >= RowOfDays || WindowHeight >= HeightOfDays * TextScale;
		Write(pane, "DayStrip", days, true);
		// The planner's stands above the date in half of its page there.
		Write(pane, "DayStripPlan", !IsLow && days, true);
	}

	/// <summary>Written on the pane only while it differs from the shared value.</summary>
	private static void Write<T>(VisualElement pane, string key, T value, T common) where T : struct
	{
		bool own = pane.Resources.TryGetValue(key, out object? present);

		if (own ? value.Equals(present) : value.Equals(common)) return;

		pane.Resources[key] = value;
		if (value.Equals(common)) pane.Resources.Remove(key);
	}

	private static readonly BindableProperty FollowedProperty = BindableProperty.CreateAttached("Followed", typeof(bool), typeof(Narrow), true,
		propertyChanged: (bindable, _, value) => ((Action<bool>)bindable.GetValue(FollowerProperty))((bool)value));

	private static readonly BindableProperty FollowerProperty = BindableProperty.CreateAttached("Follower", typeof(Action<bool>), typeof(Narrow), null);

	/// <summary>Tells a page through a view of its body when its window gets low, and when it has its height again.</summary>
	public static void WhenLow(View view, Action<bool> low) => Follow(view, "Tall", tall => low(!tall));

	/// <summary>Tells when the pane of a view gets less room than for a button beside the searched names, and when it has it again.</summary>
	public static void WhenSlim(View view, Action<bool> slim) => Follow(view, "Roomy", roomy => slim(!roomy));

	/// <summary>Tells when a pane gets too narrow for two things beside each other, and when it has the room again.</summary>
	public static void WhenStacked(View view, Action<bool> stacked) => Follow(view, "Stacked", stacked);

	/// <summary>Tells when the window gets as low as the small part of a split screen, and when it grows again.</summary>
	public static void WhenTiny(View view, Action<bool> tiny) => Follow(view, "Tiny", tiny);

	private static void Follow(View view, string token, Action<bool> changed)
	{
		view.SetValue(FollowerProperty, changed);
		view.SetDynamicResource(FollowedProperty, token);
	}

	/// <summary>The large time of a card in a narrow pane; on iOS as large as two of them and the facts have room for.</summary>
	private static double SmallTime(double width)
	{
		double time = Theme.SizeOf(24);
#if IOS
		double fits = (width - CardFrame - FactsWord * TextScale) / (2 * TimeEms) / Math.Max(1, SystemAccessibility.TextScale);

		time = Math.Min(time, Math.Round(Math.Max(fits, 14), 1));
#endif
		return time;
	}

#if IOS
	/// <summary>What is not text in a card across a pane: the pane's and the card's sides, two gaps.</summary>
	private const double CardFrame = 88;

	/// <summary>"1 Umstieg" breaks after the number, never in the word: its width at the normal size.</summary>
	private const double FactsWord = 54;

	/// <summary>The width of "21:48" in the system's semibold, in heights of its letters.</summary>
	private const double TimeEms = 2.7;
#endif

	private static IEnumerable<(string Key, object Value)> Tokens(double width)
	{
		foreach ((string, object) token in Density.TokensOf(DensityProfile.Compact)) yield return token;

		double time = SmallTime(width);
		yield return ("FontTime", time);
		yield return ("FontHeadline", time);
		yield return ("ChipLineWidth", 58d);
		yield return ("ChipLineMax", 104d);
	}
}
