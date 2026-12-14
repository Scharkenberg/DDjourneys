using DDjourneys.Core.Diagnostics;
using DDjourneys.Core.Theming;

namespace DDjourneys.Support;

/// <summary>
/// Simple mode: ONE switch (Appearance and the More tab) for larger text, roomier controls and fewer details.
/// Switching it on applies the largest text and the touch density and turns the journey cards into the simple
/// card (when to leave, the first step, when you arrive); the advanced controls bind <see cref="Off"/> and step
/// aside live (stop-over, time steps, route preferences, earlier/later on a ride, ticket advice, the board's line
/// filter). Off returns text and density to normal. Text size and density stay adjustable on their own.
/// </summary>
public sealed class SimpleMode : ObservableObject
{
	private static readonly AppSettings Settings = new();

	private SimpleMode()
	{
	}

	public static SimpleMode Current { get; } = new();

	/// <summary>Raised on the UI thread after the switch changed (cards rebuild their shape on it).</summary>
	public static event EventHandler? Changed;

	public bool IsOn
	{
		// Read once: every card, the planner and the boards ask on every build, and a stored setting is a platform call.
		get;

		set
		{
			if (value == field)
			{
				return;
			}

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
			// One change under one fade: the density goes with the text size, not after it as a second relayout.
			string density = on ? DensityProfile.TouchId : DensityProfile.NormalId;

			await Theme.SetTextSizeAsync(
				on ? TextSizeProfile.LargestId : TextSizeProfile.NormalId,
				alongside: () => Density.Set(density));
		}
		catch (Exception ex)
		{
			DiagnosticLog.Write($"[Simple] applying the look failed: {ex.Message}");
		}
	}
}
