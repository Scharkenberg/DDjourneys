using DDjourneys.Core.Theming;

namespace DDjourneys.Support;

/// <summary>
/// The width of a page's content in a wide window: lines stay readable and the content stands in the middle. What scrolls as
/// one piece limits itself (style class PageBody). A list must not: its bar and its swipe belong to the whole window, so the
/// side margins inside it grow instead (<see cref="Widen"/>). A maximum width on something with side margins is no way out:
/// MAUI measures it at the maximum and lays it out narrower, and the last line of a text is cut.
/// </summary>
public static class PageSides
{
	/// <summary>A page's content with its padding.</summary>
	public const double PageWidth = 672;

	private const double ContentWidth = 640;

	/// <summary>Everything inside <paramref name="area"/> that takes its side margins from the page tokens stands in the middle of a wide window.</summary>
	public static void Widen(VisualElement area)
	{
		area.SizeChanged += (_, _) => Fit();

		// The density changes the margins without a change of size; the event is static, so only while the page stands in a window.
		EventHandler changed = (_, _) => Fit();
		area.Loaded += (_, _) =>
		{
			Density.Changed -= changed;
			Density.Changed += changed;
			Fit();
		};
		area.Unloaded += (_, _) => Density.Changed -= changed;

		void Fit()
		{
			if (area.Width <= 0) return;

			DensityProfile spacing = Narrow.Spacing(area.Width);
			double side = Math.Max(spacing.PagePaddingHorizontal, Math.Floor((area.Width - ContentWidth) / 2));

			// Nothing of its own while the shared value does: a new density then reaches the page as everywhere.
			if (side == spacing.PagePaddingHorizontal && !area.Resources.ContainsKey("PadPageSides")) return;

			Set("PadPageSides", new Thickness(side, 0));
			Set("PadPinned", new Thickness(side, spacing.PagePaddingVertical, side, 0));
		}

		void Set(string key, Thickness margin)
		{
			if (!area.Resources.TryGetValue(key, out object? old) || old is not Thickness present || present != margin) area.Resources[key] = margin;
		}
	}
}
