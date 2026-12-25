using System.Collections.Concurrent;
using DDjourneys.Core.Models;

namespace DDjourneys.Support;

/// <summary>
/// How one non-interactive mode pill looks. Colour is never the only cue:
/// every mode also has its own shape and fill/outline treatment, so pills
/// stay distinguishable with colour-vision deficiencies or low contrast
/// sensitivity.
/// </summary>
public sealed partial class ChipLook : System.ComponentModel.INotifyPropertyChanged
{
	private readonly Color _text;
	private readonly Color _stroke;
	private readonly string? _themeKey;
	private readonly string? _strokeKey;

	// Theme-aware looks, held weakly: one static subscription for all of them (a subscription per instance kept every
	// marked chip of every followed-journeys pass alive for good).
	private static readonly List<WeakReference<ChipLook>> Live = [];

	static ChipLook() =>
		Theme.Changed += (_, _) =>
		{
			List<ChipLook> looks = [];

			lock (Live)
			{
				Live.RemoveAll(item => !item.TryGetTarget(out _));

				foreach (WeakReference<ChipLook> item in Live)
				{
					if (item.TryGetTarget(out ChipLook? look))
					{
						looks.Add(look);
					}
				}
			}

			foreach (ChipLook look in looks)
			{
				look.PropertyChanged?.Invoke(look, new(nameof(Text)));
				look.PropertyChanged?.Invoke(look, new(nameof(Stroke)));
			}
		};

	public ChipLook(Color fill, Color text, Color stroke, double strokeThickness, CornerRadius corners,
		bool dashed, string? themeKey = null, string? strokeKey = null)
	{
		Fill = fill;
		_text = text;
		_stroke = stroke;
		StrokeThickness = strokeThickness;
		Corners = corners;
		Dashed = dashed;
		_themeKey = themeKey;
		_strokeKey = strokeKey;

		if (themeKey is not null || strokeKey is not null)
		{
			lock (Live)
			{
				Live.Add(new WeakReference<ChipLook>(this));
			}
		}
	}

	public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;

	public Color Fill { get; }

	/// <summary>Whether text or rim follow the theme (the look then announces <see cref="Text"/> and <see cref="Stroke"/>).</summary>
	internal bool FollowsTheme => _themeKey is not null || _strokeKey is not null;

	/// <summary>The theme key the text follows, if any (a marked copy keeps it).</summary>
	internal string? ThemeKey => _themeKey;

	/// <summary>Text colour; follows the theme for looks created with a theme key.</summary>
	public Color Text => _themeKey is null ? _text : ThemeColor(_themeKey, _text);

	public Color Stroke => (_strokeKey ?? _themeKey) is { } key ? ThemeColor(key, _stroke) : _stroke;

	public double StrokeThickness { get; }

	public CornerRadius Corners { get; }

	public bool Dashed { get; }

	public DoubleCollection Dashes => Dashed ? [3, 2] : [];

	internal static Color ThemeColor(string key, Color fallback) =>
		Application.Current?.Resources.TryGetValue(key, out object? value) == true
		&& value is Color color ? color : fallback;
}

/// <summary>
/// Pill looks per transport mode (generic per mode, not official line colours).
/// Shape language: tram = full pill, bus = rounded square, suburban rail = leaf,
/// train = near-square, ferry = mirrored leaf, cable car = pill with a heavier rim,
/// walking = dashed outline without fill. Every ride chip wears the same thin rim, a darker shade of its own
/// fill (the old white train rim melted into a light card and made that chip look shorter).
/// </summary>
public static class ModeChips
{
	private static readonly CornerRadius Pill = new(100);
	private static readonly CornerRadius Square = new(5);
	// CornerRadius(topLeft, topRight, bottomLeft, bottomRight): a leaf rounds OPPOSITE corners
	private static readonly CornerRadius Leaf = new(13, 2, 2, 13);
	private static readonly CornerRadius LeafMirrored = new(2, 13, 13, 2);
	private static readonly CornerRadius Block = new(2);

	/// <summary>The walk: one shared instance, its muted colours follow the theme through property-change notifications.</summary>
	public static readonly ChipLook Walk = new(Colors.Transparent, Colors.Gray, Colors.Gray, 1.5, Pill, true, "InkMuted");

	// The bike feeder leg: the walk's shape, but solid — riding is not strolling.
	private static readonly ChipLook BikeLook =
		new(Colors.Transparent, Colors.Gray, Colors.Gray, 1.5, Pill, false, "InkMuted");

	// One look per mode and colour, shared by every chip of it: lists make hundreds of chips, and rows that show the
	// same look compare as equal.
	private static readonly ConcurrentDictionary<(TransitMode Mode, uint Fill, bool Marked), ChipLook> Looks = new();

	public static ChipLook For(TransitMode mode)
	{
		Color color = ModeColors.For(mode);

		return Looks.GetOrAdd((mode, color.ToUint(), false), static (key, fill) => Create(key.Mode, fill), color);
	}

	private static ChipLook Create(TransitMode mode, Color fill) =>
		mode switch
		{
			TransitMode.Tram => Solid(fill, Pill),
			TransitMode.Bus => Solid(fill, Square),
			TransitMode.SuburbanRail => Solid(fill, Leaf),
			TransitMode.Ferry => Solid(fill, LeafMirrored),
			TransitMode.CableCar => Solid(fill, Pill, 2),
			TransitMode.Walk => Walk,
			TransitMode.Bike => BikeLook,

			// Trains and everything else
			_ => Solid(fill, Block)
		};

	/// <summary>The same chip with the accent as its outline (following the theme): the ride that is under way.</summary>
	public static ChipLook Marked(TransitMode mode)
	{
		ChipLook plain = For(mode);

		return Looks.GetOrAdd((mode, plain.Fill.ToUint(), true),
			static (_, look) => new ChipLook(look.Fill, look.Text, Colors.White, Math.Max(2.5, look.StrokeThickness),
				look.Corners, false, themeKey: look.ThemeKey, strokeKey: "Accent"), plain);
	}

	private static ChipLook Solid(Color fill, CornerRadius corners, double rim = 1) =>
		new(fill, Colors.White, fill.WithLuminosity(fill.GetLuminosity() * 0.7f), rim, corners, false);
}
