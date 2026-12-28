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
	public static void Widen(VisualElement area) =>
		area.SizeChanged += (_, _) =>
		{
			if (Application.Current?.Resources is not { } shared || !shared.TryGetValue("PadPageSides", out object? value) || value is not Thickness sides) return;

			double side = Math.Max(sides.Left, Math.Floor((area.Width - ContentWidth) / 2));

			// Nothing of its own while the shared value does: a new density then reaches the page as everywhere.
			if (side == sides.Left && !area.Resources.ContainsKey("PadPageSides")) return;

			Set("PadPageSides", new Thickness(side, 0));

			if (shared.TryGetValue("PadPinned", out value) && value is Thickness pinned) Set("PadPinned", new Thickness(side, pinned.Top, side, pinned.Bottom));

			void Set(string key, Thickness margin)
			{
				if (!area.Resources.TryGetValue(key, out object? old) || old is not Thickness present || present != margin) area.Resources[key] = margin;
			}
		};
}
