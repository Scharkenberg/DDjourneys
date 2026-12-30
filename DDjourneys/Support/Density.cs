using DDjourneys.Core.Diagnostics;
using System.Runtime.CompilerServices;
using DDjourneys.Core.Theming;

namespace DDjourneys.Support;

/// <summary>
/// The UI density in effect (compact, normal, larger touch targets) and the shared spacing resources.
/// <para>
/// Same approach as <see cref="Theme"/>: the shared resources (SpaceS, PadCard, PadPage, …) are rewritten in
/// place in the application dictionary, so every DynamicResource consumer follows at once; values written
/// straight into XAML go through <see cref="Dense"/>, which re-applies them from <see cref="Changed"/>.
/// </para>
/// </summary>
public static class Density
{
	private static readonly ConditionalWeakTable<Page, StrongBox<int>> Stamps = [];
	private static readonly Dictionary<string, object> Current = [];

	private static Application? _app;
	private static AppSettings? _settings;
	private static int _version;

	public static event EventHandler? Changed;

	public static DensityProfile Profile { get; private set; } = DensityProfile.Normal;

	public static void Initialize(Application app, AppSettings settings)
	{
		_app = app;
		_settings = settings;

		Profile = DensityProfile.Find(settings.UiDensity);
		WriteTokens();
	}

	/// <summary>Switches the density and updates everything that is already on screen.</summary>
	public static void Set(string id)
	{
		DensityProfile profile = DensityProfile.Find(id);

		if (profile == Profile) return;

		Profile = profile;
		_settings?.UiDensity = profile.Id;

		try
		{
			WriteTokens();
			_version++;
			Dense.Refresh();
		}
		catch (Exception ex) { DiagnosticLog.Write($"Density apply failed: {ex}"); }

		Changed?.Invoke(null, EventArgs.Empty);
	}

	/// <summary>A page that was just built stands on the tokens of this moment (see <c>Theme.Born</c>).</summary>
	public static void Born(Page page)
	{
		Stamps.TryAdd(page, new StrongBox<int>(_version));
	}

	/// <summary>
	/// Makes sure a page that is about to be shown carries the current spacing resources, even if it was not
	/// reached when the density changed (same reason and trick as <see cref="Theme.Revalidate"/>).
	/// </summary>
	public static void Revalidate(Page page)
	{
		if (Stamps.TryGetValue(page, out StrongBox<int>? box) && box.Value == _version) return;

		Stamps.AddOrUpdate(page, new StrongBox<int>(_version));

		if (_version > 0) Theme.Announce(page, Current);
	}

	private static void WriteTokens()
	{
		if (_app is null) return;

		ResourceDictionary resources = _app.Resources;

		foreach ((string key, object value) in TokensOf(Profile))
		{
			Current[key] = value;
			resources[key] = value;
		}
	}

	/// <summary>The spacing tokens of a density.</summary>
	internal static IEnumerable<(string Key, object Value)> TokensOf(DensityProfile p)
	{
		yield return ("SpaceXS", p.SpaceXS);
		yield return ("SpaceS", p.SpaceS);
		yield return ("SpaceM", p.SpaceM);
		yield return ("SpaceL", p.SpaceL);
		yield return ("SpaceXL", p.SpaceXL);
		// Text starts at one edge in every card: the sides are those of a row (Dense.Padding="12,8").
		double cardSide = p.PaddingHorizontal(12);
		yield return ("PadCard", new Thickness(cardSide, p.CardPadding));
		yield return ("PadCardOpen", new Thickness(cardSide, p.CardPadding, cardSide, 0));
		yield return ("PadPage", new Thickness(p.PagePaddingHorizontal, p.PagePaddingVertical));
		yield return ("PadPageSides", new Thickness(p.PagePaddingHorizontal, 0));
		yield return ("PadPinned", new Thickness(p.PagePaddingHorizontal, p.PagePaddingVertical, p.PagePaddingHorizontal, 0));
		// The header's icons (24 dp glyphs in 40 dp targets) line up with the page's content edge: 8 dp less at each side.
		double headerSide = Math.Max(0, p.PagePaddingHorizontal - 8);
		yield return ("PadHeader", new Thickness(headerSide, 0, headerSide, 0));
		yield return ("PadField", new Thickness(p.FieldPaddingHorizontal, p.FieldPaddingVertical));
		yield return ("SectionGap", new Thickness(0, p.SectionGap, 0, 0));
	}
}
