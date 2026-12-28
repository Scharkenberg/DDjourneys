namespace DDjourneys.Support;

public enum GlassKind
{
	None,

	/// <summary>Clear glass with round ends: the header's buttons.</summary>
	Control,

	/// <summary>The layer of the page header, under which the content scrolls.</summary>
	Bar,

	/// <summary>A card that floats over the map.</summary>
	Panel,

	/// <summary>A popup sheet.</summary>
	Sheet
}

/// <summary>
/// Marks a <see cref="Border"/> that floats above content: on iOS it is made of the system's glass
/// (<c>Platforms/iOS/GlassView</c>) instead of its own fill and outline. The other platforms ignore the mark. What is
/// read (cards, lists, the timeline) never wears glass.
/// </summary>
public static class Glass
{
	public static readonly BindableProperty KindProperty =
		BindableProperty.CreateAttached("Kind", typeof(GlassKind), typeof(Glass), GlassKind.None);

	public static GlassKind GetKind(BindableObject view) => (GlassKind)view.GetValue(KindProperty);

	public static void SetKind(BindableObject view, GlassKind value) => view.SetValue(KindProperty, value);
}
