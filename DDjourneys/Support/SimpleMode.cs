using DDjourneys.Core.Diagnostics;
using DDjourneys.Core.Theming;

namespace DDjourneys.Support;

/// <summary>
/// Simple mode: ONE switch (the top of Settings) for larger text, roomier controls and fewer details.
/// Switching it on applies the largest text and the touch density and turns the journey cards into the simple
/// card (when to leave, the first step, when you arrive); the advanced controls bind <see cref="Off"/> and step
/// aside live (adding a stopover, time steps, route preferences, earlier/later on a ride, ticket advice, the board's line
/// filter). Off brings back the text size and density from before, except where another was chosen meanwhile: that one stays.
/// </summary>
public sealed class SimpleMode : ObservableObject
{
	private static readonly AppSettings Settings = new();

	private SimpleMode() { }

	public static SimpleMode Current { get; } = new();

	/// <summary>Raised on the UI thread after the switch changed (cards rebuild their shape on it).</summary>
	public static event EventHandler? Changed;

	public bool IsOn
	{
		// Read once: every card, the planner and the boards ask on every build, and a stored setting is a platform call.
		get;
		set
		{
			if (value == field) return;

			field = value;
			Settings.SimpleCards = value;

			OnPropertyChanged();
			OnPropertyChanged(nameof(Off));
			Changed?.Invoke(this, EventArgs.Empty);

			_ = ApplyLookAsync(value);
		}
	} = Settings.SimpleCards;

	/// <summary>For XAML visibility of the advanced controls.</summary>
	public bool Off => !IsOn;

	private static async Task ApplyLookAsync(bool on)
	{
		try
		{
			// Kept once: a quick off and on again must not take the mode's own look for the user's.
			if (on && Settings.DensityBeforeSimple.Length == 0)
			{
				Settings.TextSizeBeforeSimple = Theme.TextSize;
				Settings.DensityBeforeSimple = Density.Profile.Id;
			}

			string textSize = on ? TextSizeProfile.LargestId
				: Theme.TextSize == TextSizeProfile.LargestId ? Settings.TextSizeBeforeSimple : Theme.TextSize;
			string density = on ? DensityProfile.TouchId
				: Density.Profile.Id == DensityProfile.TouchId ? Settings.DensityBeforeSimple : Density.Profile.Id;

			// One change under one fade: the density goes with the text size, not after it as a second relayout.
			await Theme.SetTextSizeAsync(textSize, alongside: () =>
			{
				Density.Set(density);

				if (Current.IsOn) return;

				Settings.TextSizeBeforeSimple = "";
				Settings.DensityBeforeSimple = "";
			});
		}
		catch (Exception ex) { DiagnosticLog.Write($"[Simple] applying the look failed: {ex.Message}"); }
	}
}
