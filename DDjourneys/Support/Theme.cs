using DDjourneys.Core.Diagnostics;
using DDjourneys.Core.Providers.Abstractions;
using DDjourneys.Core.Theming;
using System.Runtime.CompilerServices;

namespace DDjourneys.Support;

/// <summary>
/// Applies the appearance: mode (system/light/dark), colour set and font face.
/// All values live as keyed entries in Application.Resources and are updated IN PLACE, so every
/// DynamicResource consumer is notified (replacing a whole merged dictionary does not reliably reach
/// everything that is already drawn). Two safeguards cover what in-place updates can miss:
/// pages that were not reached (e.g. further down the navigation stack) are re-validated when they appear
/// (<see cref="Revalidate"/>). State-dependent colours must use <see cref="Themed"/>, never DynamicResource
/// setters in VisualStates or Triggers (MAUI drops the style's registration when such a setter is unapplied).
/// Code that caches a theme colour should listen to <see cref="Changed"/>.
/// </summary>
public static class Theme
{
	public const string ModeSystem = "system";
	public const string ModeLight = "light";
	public const string ModeDark = "dark";
	public const string ModeSun = "sun";

	/// <summary>iOS: the page's ground, the accent's hue at the top running out into the background colour.</summary>
	public const string Backdrop = "Backdrop";

	private static readonly string[] BrushKeys = ["Outline", "Hairline", "Accent", "Surface", "Ink", "AccentSoft", "OnAccent"];

	// Everything currently written to Application.Resources by the theme (colours, brushes, fonts).
	private static readonly Dictionary<string, object> Current = [];

	// The palette as chosen, before a window material made parts of it translucent: what drawing code and
	// native chrome (status bar, share image) must use.
	private static readonly Dictionary<string, Color> Solid = [];
	private static readonly ConditionalWeakTable<Element, StampBox> Stamps = [];

	// Roots of view trees that the window's own tree does not reach (lent pages' slots, pages that were built but are
	// not shown, popups). The in-place update of Application.Resources notifies only what hangs under a window.
	private static readonly List<WeakReference<VisualElement>> Tracked = [];

	// Keys whose value changed in the latest Apply: all a sweep has to announce.
	private static readonly HashSet<string> ChangedKeys = [];

	private static Application? _app;
	private static AppSettings? _settings;
	private static int _version;
	private static bool _applying;
	private static bool _materialDirty;

	public static event EventHandler? Changed;

	/// <summary>
	/// The palette plus "Hairline", the contour of cards: the ink at a fifth over the surface, so it is thin and
	/// neutral in every colour set (the set's own outline framed every card in its hue: loud with a vivid set).
	/// The contrast set keeps its full outline.
	/// </summary>
	private static IEnumerable<KeyValuePair<string, Color>> WithHairline(
		IReadOnlyDictionary<string, Color> palette, bool contrast)
	{
		foreach (KeyValuePair<string, Color> entry in palette) yield return entry;

		Color surface = palette["Surface"];
		Color ink = palette["Ink"];
#if IOS
		// The ground and the surface tell cards apart; the contour is only felt. In pure black both are the same: it has to do.
		float share = surface.Equals(palette["Bg"]) ? 0.22f : 0.07f;
#else
		const float share = 0.22f;
#endif

		yield return new(
			"Hairline",
			contrast
				? palette["Outline"]
				: Color.FromRgb(
					surface.Red + ((ink.Red - surface.Red) * share),
					surface.Green + ((ink.Green - surface.Green) * share),
					surface.Blue + ((ink.Blue - surface.Blue) * share)));
	}

	/// <summary>Follows <see cref="Changed"/> while <paramref name="on"/>: one subscription at most, however often it is asked.</summary>
	public static void Follow(EventHandler handler, ref bool following, bool on)
	{
		if (following == on) return;

		if (on)
		{
			Changed += handler;
		}
		else
		{
			Changed -= handler;
		}

		following = on;
	}

	/// <summary>
	/// The layer under a popup sheet: the page colour, opaque (the palette itself may be translucent under a window
	/// material), repainted on theme changes while the popup is loaded (reparenting can fire Loaded more often than Unloaded).
	/// </summary>
	public static void PaintSheetBase(VisualElement popup, VisualElement layer)
	{
		bool following = false;
		void Paint() => layer.BackgroundColor = ColorOf("Bg", Colors.Transparent);
		EventHandler changed = (_, _) => popup.Dispatcher.Dispatch(Paint);

		Paint();
		popup.Loaded += (_, _) => Follow(changed, ref following, true);
		popup.Unloaded += (_, _) => Follow(changed, ref following, false);
	}

#if IOS
	private static (Color Top, Color Bottom) _backdrop;

	/// <summary>
	/// The accent's hue at about the background's own lightness (<see cref="Core.Theming.MaterialProfile.Tint"/>), so text on
	/// it stays as readable as on the plain background; pure black stays black.
	/// </summary>
	private static bool SetBackdrop(ResourceDictionary resources, bool dark, bool plain)
	{
		Color bottom = Solid["Bg"];
		Core.Theming.Rgb ground = ToRgb(bottom), accent = ToRgb(Solid["Accent"]);
		Core.Theming.Rgb glow = Core.Theming.MaterialProfile.Tint(ground, accent, dark ? 0.5 : 0.26);

		// A dark ground needs a little light, too: hue alone is not seen there.
		if (dark && ground != Core.Theming.Rgb.Black) glow = glow.Mix(accent, 0.08);

		Color top = plain ? bottom : ToColor(glow);

		if (_backdrop == (top, bottom)) return false;

		_backdrop = (top, bottom);
		LinearGradientBrush brush =
			new([new GradientStop(top, 0), new GradientStop(bottom, 0.6f)], new Point(0.5, 0), new Point(0.5, 1));
		Current[Backdrop] = brush;
		ChangedKeys.Add(Backdrop);
		resources[Backdrop] = brush;

		return true;
	}

	private static Core.Theming.Rgb ToRgb(Color color)
	{
		color.ToRgb(out byte r, out byte g, out byte b);

		return new(r, g, b);
	}

	private static Color ToColor(Core.Theming.Rgb color) => Color.FromRgb(color.R, color.G, color.B);
#endif

	/// <summary>The page background of the palette in effect; the system bars wear it.</summary>
	public static Color BarColor =>
		Solid.TryGetValue("Bg", out Color? color) && color is not null ? color : IsDark
				? Colors.Black
				: Colors.White;

	/// <summary>What is in effect: the chosen mode, or what the sun mode resolved to (diagnostics).</summary>
	public static string EffectiveMode =>
		Mode == ModeSun ? IsDark ? ModeDark + " (sun)" : ModeLight + " (sun)" : Mode;

	/// <summary>Whether the palette currently in effect is a dark one.</summary>
	public static bool IsDark { get; private set; }

	public static string Mode { get; private set; } = ModeSystem;

	/// <summary>The provider's central city, where the sun mode reads sunrise and sunset from. Set by the app start.</summary>
	public static Func<MapCenter?>? SunCenter { get; set; }

	/// <summary>How long before sunrise and after sunset the switch happens (the sky is lit first and last).</summary>
	private static readonly TimeSpan TwilightOffset = TimeSpan.FromMinutes(20);

	private static readonly Lock SunGate = new();
	private static System.Threading.Timer? _sunTimer;

	/// <summary>
	/// The colour set in effect. While the system asks for high contrast it is the high-contrast set, until another one is
	/// chosen; the choice from before stays stored and returns when the system stops asking.
	/// </summary>
	public static string ColorId => SystemAccessibility.HighContrast && !_overContrast ? ColorCatalog.ContrastId : _chosenColor;

	private static string _chosenColor = ColorCatalog.DefaultId;
	private static bool _overContrast;

	public static bool PureBlack { get; private set; } = true;

	public static string Font { get; private set; } = FontCatalog.SystemId;

	/// <summary>The app-side text size (B11): "normal", "large" or "largest"; scales the type-scale tokens.</summary>
	public static string TextSize { get; private set; } = Core.Theming.TextSizeProfile.NormalId;

	/// <summary>The factor of <see cref="TextSize"/> on the type-scale tokens and the row scaling.</summary>
	public static double TextFactor => Core.Theming.TextSizeProfile.FactorOf(TextSize);

	public static void Initialize(Application app, AppSettings settings)
	{
		_app = app;
		_settings = settings;

		settings.MigrateAppearance();

		Mode = Normalize(settings.ThemeMode);
		_chosenColor = ColorCatalog.Find(settings.ThemeColor).Id;
		_overContrast = settings.ThemeOverContrast;
		HeedSystemContrast();
		PureBlack = settings.ThemePureBlack;
		Font = FontCatalog.Normalize(settings.FontFace);
		TextSize = Core.Theming.TextSizeProfile.Normalize(settings.TextSize);
		Material.Initialize(settings);

		ModeColorSet.Initialize(app, settings);

		// The sun mode without a centre follows the OS like the system mode.
		app.RequestedThemeChanged += (_, _) =>
		{
			if (Mode == ModeSystem || (Mode == ModeSun && SunCenter?.Invoke() is null))
			{
				Apply();
			}
		};

		// The system's high-contrast setting selects the high-contrast colour set; any other can still be chosen.
		SystemAccessibility.Changed += (_, _) => MainThread.BeginInvokeOnMainThread(() =>
		{
			HeedSystemContrast();
			Apply();
		});

		Apply();
	}

	/// <summary>A choice made against the system's high contrast ends with it: asked for anew, it selects its set again.</summary>
	private static void HeedSystemContrast()
	{
		if (!SystemAccessibility.HighContrast) SetOverContrast(false);
	}

	private static void SetOverContrast(bool value)
	{
		_overContrast = value;
		_settings?.ThemeOverContrast = value;
	}

	public static Task SetModeAsync(string mode)
	{
		string value = Normalize(mode);

		return ChangeAsync(
			() =>
			{
				if (value == Mode) return false;

				Mode = value;
				_settings?.ThemeMode = value;

				return true;
			});
	}

	public static Task SetColorAsync(string colorId)
	{
		string value = ColorCatalog.Find(colorId).Id;

		return ChangeAsync(
			() =>
			{
				if (value == ColorId) return false;

				if (SystemAccessibility.HighContrast)
				{
					SetOverContrast(value != ColorCatalog.ContrastId);

					// Back to what the system asks for: the choice from before stays for later.
					if (!_overContrast) return true;
				}

				_chosenColor = value;
				_settings?.ThemeColor = value;

				return true;
			});
	}

	public static Task SetPureBlackAsync(bool pureBlack) =>
		ChangeAsync(
			() =>
			{
				if (pureBlack == PureBlack) return false;

				PureBlack = pureBlack;
				_settings?.ThemePureBlack = pureBlack;

				return true;
			});

	/// <summary>
	/// Windows: the window material (none, mica, micaalt, acrylic). Pure black excludes a material in dark mode and is
	/// on by default, so choosing a material switches pure black off - otherwise the choice showed nothing.
	/// </summary>
	public static Task SetMaterialAsync(string materialId) =>
		ChangeAsync(
			() =>
			{
				bool changed = Material.SetMaterial(materialId);

				if (Material.Id != MaterialProfile.None && PureBlack)
				{
					PureBlack = false;
					_settings?.ThemePureBlack = false;
					changed = true;
				}

				return changed;
			},
			notify: true);

	/// <summary>Windows: how far the window material reaches into the surfaces.</summary>
	public static Task SetMaterialSurfacesAsync(string surfacesId) =>
		ChangeAsync(() => Material.SetSurfaces(surfacesId), notify: true);

	public static Task SetFontAsync(string fontId)
	{
		string value = FontCatalog.Normalize(fontId);

		return ChangeAsync(
			() =>
			{
				if (value == Font) return false;

				Font = value;
				_settings?.FontFace = value;

				return true;
			});
	}

	/// <param name="alongside">Applied under the same fade as the text size (simple mode sets the density with it), also
	/// when the text size itself does not change.</param>
	public static Task SetTextSizeAsync(string id, Action? alongside = null)
	{
		string value = Core.Theming.TextSizeProfile.Normalize(id);

		return ChangeAsync(
			() =>
			{
				if (value == TextSize) return false;

				TextSize = value;
				_settings?.TextSize = value;

				return true;
			},
			alongside: alongside);
	}

	/// <summary>A colour of the palette currently in effect (for code that draws outside the view tree).</summary>
	public static Color ColorOf(string key, Color fallback) =>
		Solid.TryGetValue(key, out Color? color) && color is not null
			? color
			: Current.TryGetValue(key, out object? value) && value is Color current ? current : fallback;

	/// <summary>Re-reads OS-dependent inputs (system accent, OS dark mode). Cheap when nothing changed.</summary>
	public static void Refresh() => Apply();

	/// <summary>
	/// Registers the root of a view tree that can be outside the window's own tree (a lent page's slot, a popup, a page
	/// that is built but not shown). Every theme change then announces the new values to it directly.
	/// </summary>
	public static void Track(VisualElement root)
	{
		lock (Tracked)
		{
			Tracked.RemoveAll(item => !item.TryGetTarget(out VisualElement? live) || ReferenceEquals(live, root));
			Tracked.Add(new WeakReference<VisualElement>(root));
		}
	}

	/// <summary>
	/// A root that was just built stands on the resources of this moment: it is marked as up to date, so its
	/// first appearance does not announce every theme key through its whole tree (once per key, down every
	/// element, on every page that is opened - while the page is being laid out and animated in). A theme that
	/// changes before it appears still reaches it: the mark is the version it was built under.
	/// </summary>
	public static void Born(VisualElement root)
	{
		if (!Stamps.TryGetValue(root, out _))
		{
			Stamps.Add(root, new StampBox(_version));
		}
	}

	/// <summary>
	/// Makes sure a tree that is about to be shown reflects the current theme, even if it was not reached when the theme
	/// changed. Call from OnAppearing (pages) or when a lent slot is built. Cheap when it is up to date.
	/// </summary>
	public static void Revalidate(VisualElement root)
	{
		Track(root);

		if (Stamps.TryGetValue(root, out StampBox? box) && box.Version == _version) return;

		Stamps.Remove(root);
		Stamps.Add(root, new StampBox(_version));

		Announce(root, Current.Keys);
	}

	/// <summary>
	/// After a change: every tree this app owns hears the keys that changed, whether or not the window's tree reaches it
	/// (shell, pages on the stack, modal pages, lent slots, popups).
	/// </summary>
	private static void Sweep()
	{
		if (_app is null)
		{
			ChangedKeys.Clear();

			return;
		}

		string[] keys = [.. ChangedKeys];
		ChangedKeys.Clear();

		if (keys.Length == 0) return;

		List<VisualElement> roots = [];

		foreach (Window window in _app.Windows)
		{
			if (window.Page is not { } root) continue;

			roots.Add(root);

			if (root is Shell shell)
			{
				AddPages(roots, shell.Navigation.NavigationStack);
				AddPages(roots, shell.Navigation.ModalStack);
			}
			else if (root.Navigation is { } navigation)
			{
				AddPages(roots, navigation.NavigationStack);
				AddPages(roots, navigation.ModalStack);
			}
		}

		lock (Tracked)
		{
			Tracked.RemoveAll(item => !item.TryGetTarget(out _));

			foreach (WeakReference<VisualElement> item in Tracked)
			{
				if (item.TryGetTarget(out VisualElement? live))
				{
					roots.Add(live);
				}
			}
		}

		List<VisualElement> distinct = [.. roots.Distinct()];
		int announced = 0;

		foreach (VisualElement root in distinct)
		{
			Stamps.Remove(root);
			Stamps.Add(root, new StampBox(_version));

			// Writing the application's resources has reached whatever hangs under a window: once is enough.
			if (HangsInWindow(root)) continue;

			Announce(root, keys);
			announced++;
		}

		DiagnosticLog.Write($"[Theme] {keys.Length} keys changed; announced to {announced} of {distinct.Count} roots, the others hang in a window");
	}

	private static bool HangsInWindow(Element? element)
	{
		while (element is not null and not Application) element = element.Parent;

		return element is not null;
	}

	private static void AddPages(List<VisualElement> roots, IEnumerable<Page?> pages)
	{
		foreach (Page? page in pages)
		{
			if (page is not null)
			{
				roots.Add(page);
			}
		}
	}

	/// <summary>
	/// Merging the values into the root's own dictionary notifies every DynamicResource below it, in one pass through the
	/// tree for all keys; taking them out again lets the tree follow the application-level values afterwards. A key the root
	/// defines itself wins over a merged one.
	/// </summary>
	private static void Announce(VisualElement root, IEnumerable<string> keys)
	{
		if (Current.Count == 0) return;

		try
		{
			var values = new ResourceDictionary();

			foreach (string key in keys)
			{
				if (Current.TryGetValue(key, out object? value)) values[key] = value;
			}

			root.Resources.MergedDictionaries.Add(values);
			root.Resources.MergedDictionaries.Remove(values);
		}
		catch (Exception ex) { DiagnosticLog.Write($"Theme announce failed: {ex.Message}"); }
	}

	private static string Normalize(string? mode) =>
		mode?.ToLowerInvariant() switch
		{
			ModeLight => ModeLight,
			ModeSun => ModeSun,
			ModeDark => ModeDark,
			_ => ModeSystem
		};

	/// <summary>
	/// Night in the sun mode: the sun is down (with the twilight margin) at the provider's central
	/// city. Without a centre to compute from, the OS decides, like in the system mode.
	/// </summary>
	private static bool SunIsDark()
	{
		if (SunCenter?.Invoke() is not { } center) return _app?.PlatformAppTheme == AppTheme.Dark;

		return !SunTimes.IsDaylight(center.Latitude, center.Longitude, DateTimeOffset.Now, TwilightOffset);
	}

	/// <summary>
	/// One timer for the next sun switch (sunrise minus, sunset plus the twilight margin): its callback
	/// re-applies the theme and arms the next one. Resume re-applies too (Theme.Refresh), so sleep and
	/// clock drift need no polling. Anything but the sun mode disposes the timer.
	/// </summary>
	private static void UpdateSunTimer()
	{
		lock (SunGate)
		{
			_sunTimer?.Dispose();
			_sunTimer = null;

			if (Mode != ModeSun
				|| SunCenter?.Invoke() is not { } center
				|| SunTimes.NextSwitch(center.Latitude, center.Longitude, DateTimeOffset.Now, TwilightOffset) is not { } boundary)
			{
				return;
			}

			// Strictly after now, so a switch that just happened never re-arms a zero timer.
			TimeSpan due = boundary - DateTimeOffset.Now + TimeSpan.FromSeconds(1);

			if (due < TimeSpan.Zero)
			{
				due = TimeSpan.Zero;
			}

			// The timer fires on a thread pool thread: views are touched on the UI thread only (hard rule).
			_sunTimer = new System.Threading.Timer(
				_ => MainThread.BeginInvokeOnMainThread(
					() =>
					{
						if (Mode == ModeSun)
						{
							Apply();
						}
					}),
				null,
				due,
				Timeout.InfiniteTimeSpan);
		}
	}

	private static async Task ChangeAsync(Func<bool> mutate, bool notify = false, Action? alongside = null)
	{
		if (!mutate())
		{
			alongside?.Invoke();

			return;
		}

		// The window material itself changes without a colour change (Mica to Mica Alt): tell the platform.
		_materialDirty |= notify;

		VisualElement? page = null;
		// The Animations setting and the system's reduce-motion both decide (Motion.Enabled).
		bool animate = Motion.Enabled;

		try
		{
			page = Shell.Current?.CurrentPage;

			if (animate && page is not null)
			{
				await page.FadeToAsync(0.0, 90, Easing.CubicIn);
			}
		}
		catch (Exception ex) { DiagnosticLog.Write($"Theme fade-out skipped: {ex.Message}"); }

		try
		{
			alongside?.Invoke();
			Apply();
		}
		finally
		{
			try
			{
				if (animate && page is not null)
				{
					page.Opacity = 0;
					await page.FadeToAsync(1.0, 180, Easing.CubicOut);
				}
			}
			catch (Exception ex)
			{
				DiagnosticLog.Write($"Theme fade-in skipped: {ex.Message}");

				page?.Opacity = 1;
			}
		}
	}

	private static void Apply()
	{
		if (_app is null || _applying) return;

		_applying = true;

		try
		{
			// 1. Native chrome (status bar, dialogs, default controls) follows Light/Dark.
			//    "system" hands control back to the OS by clearing UserAppTheme.
			//    This must happen BEFORE the mode is resolved: RequestedTheme keeps
			//    returning the previously forced mode until it is cleared.
			// The sun mode is forced like light and dark: the OS setting is irrelevant to it.
			bool sunDark = Mode == ModeSun && SunIsDark();

			AppTheme native = Mode switch
			{
				ModeLight => AppTheme.Light,
				ModeDark => AppTheme.Dark,
				ModeSun => sunDark ? AppTheme.Dark : AppTheme.Light,
				_ => AppTheme.Unspecified
			};

			if (_app.UserAppTheme != native)
			{
				_app.UserAppTheme = native;
			}

			// PlatformAppTheme ignores UserAppTheme, so it always reports the OS.
			bool dark = Mode switch
			{
				ModeLight => false,
				ModeDark => true,
				ModeSun => sunDark,
				_ => _app.PlatformAppTheme == AppTheme.Dark
			};

			// 2. Colours and fonts, written in place; only entries that differ are touched.
			//    A window material (Windows 11) makes background and surfaces translucent layers.
			// A material would make the black and white of the high-contrast set translucent.
			string colorId = ColorId;
			bool materialWas = Material.Active;
			Material.Resolve(dark, PureBlack, opaque: colorId == ColorCatalog.ContrastId);

			ResourceDictionary resources = _app.Resources;
			bool changed = materialWas != Material.Active || _materialDirty;

			IReadOnlyDictionary<string, Color> palette = ColorCatalog.Resolve(colorId, dark, PureBlack);

			foreach ((string key, Color solid) in WithHairline(palette, colorId == ColorCatalog.ContrastId))
			{
				Solid[key] = solid;

				Color color = Material.Tint(key, solid, dark);

				if (Current.TryGetValue(key, out object? old) && old is Color oldColor && oldColor == color)
				{
					continue;
				}

				changed = true;
				ChangedKeys.Add(key);
				Current[key] = color;
				resources[key] = color;

				if (BrushKeys.Contains(key))
				{
					var brush = new SolidColorBrush(color);
					Current[key + "Brush"] = brush;
					ChangedKeys.Add(key + "Brush");
					resources[key + "Brush"] = brush;
				}
			}

#if IOS
			changed |= SetBackdrop(resources, dark, colorId == ColorCatalog.ContrastId);
#endif

			(string regular, string semibold) = FontCatalog.Families(Font);

			changed |= SetText(resources, "FontRegular", regular);
			changed |= SetText(resources, "FontSemibold", semibold);

			// The type-scale tokens scale with the app-side text size (B11); the styles read them as
			// DynamicResource, so a change reaches every styled label.
			double factor = TextFactor;

			foreach ((string key, double size) in Core.Theming.TextSizeProfile.Tokens)
			{
				changed |= SetDouble(resources, key, Math.Round(size * factor, 1));
			}

			bool darkChanged = IsDark != dark;
			IsDark = dark;

			if (!changed && !darkChanged) return;

			_version++;

			if (_materialDirty || materialWas != Material.Active)
			{
				_materialDirty = false;
				Material.Raise();
			}

#if ANDROID
			// System bars: the palette's background, with icons that stay legible on this theme.
			// The activity may not exist yet (first call during app start); MainActivity repeats this.
			DDjourneys.Platforms.Android.SystemBars.Apply(
				Microsoft.Maui.ApplicationModel.Platform.CurrentActivity,
				dark);
#endif

			foreach (Window window in _app.Windows)
			{
				if (window.Page is { } root)
				{
					Stamps.Remove(root);
					Stamps.Add(root, new StampBox(_version));
				}
			}

			Sweep();

			Changed?.Invoke(null, EventArgs.Empty);
			UiDiagnostics.ThemeChanged();
		}
		catch (Exception ex) { DiagnosticLog.Write($"Theme apply failed: {ex}"); }
		finally
		{
			_applying = false;

			// Every exit path re-arms the sun boundary timer: entering the sun mode without a colour
			// change (already dark) must arm it too, not only a visible change.
			UpdateSunTimer();
		}
	}

	private static bool SetDouble(ResourceDictionary resources, string key, double value)
	{
		if (Current.TryGetValue(key, out object? old) && old is double number && Math.Abs(number - value) < 0.01)
		{
			return false;
		}

		Current[key] = value;
		ChangedKeys.Add(key);
		resources[key] = value;

		return true;
	}

	private static bool SetText(ResourceDictionary resources, string key, string value)
	{
		if (Current.TryGetValue(key, out object? old) && old is string text && text == value) return false;

		Current[key] = value;
		ChangedKeys.Add(key);
		resources[key] = value;

		return true;
	}

	private sealed class StampBox(int version)
	{
		public int Version { get; } = version;
	}
}
