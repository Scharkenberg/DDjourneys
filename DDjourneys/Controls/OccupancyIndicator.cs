using DDjourneys.Core.Models;
using DDjourneys.Support;

namespace DDjourneys.Controls;

/// <summary>
/// Occupancy as three dots, the granularity the provider really has (many seats, few seats, standing room): one, two or
/// three filled, the rest hollow. One icon, so it costs a row one view; hidden while the level is unknown. The colour
/// (green, amber, red) only reinforces the count.
/// </summary>
public sealed partial class OccupancyIndicator : Icon
{
	public static readonly BindableProperty LevelProperty = BindableProperty.Create(nameof(Level),
		typeof(OccupancyLevel), typeof(OccupancyIndicator), OccupancyLevel.Unknown,
		propertyChanged: (bindable, _, _) => ((OccupancyIndicator)bindable).Show());

	public OccupancyIndicator()
	{
		Size = 24;
		// The dots fill a third of the icon's height: a line of text beside them keeps its own.
		Margin = new Thickness(0, -8);
		HorizontalOptions = LayoutOptions.Start;
		IsVisible = false;
		AutomationProperties.SetIsInAccessibleTree(this, true);
	}

	public OccupancyLevel Level { get => (OccupancyLevel)GetValue(LevelProperty); set => SetValue(LevelProperty, value); }

	private void Show()
	{
		(IconGlyph glyph, string tone) = DotsFor(Level) switch
		{
			0 => (IconGlyph.None, "OnTime"),
			1 => (IconGlyph.DotsOne, "OnTime"),
			2 => (IconGlyph.DotsTwo, "Delay"),
			_ => (IconGlyph.DotsThree, "Cancelled")
		};

		Glyph = glyph;
		IsVisible = glyph != IconGlyph.None;
		SetDynamicResource(ColorProperty, tone);

		string? text = TimelineRowFactory.FormatOccupancy(Level);
		ToolTipProperties.SetText(this, text ?? string.Empty);
		SemanticProperties.SetDescription(this, text);
	}

	/// <summary>Number of filled dots: 1 = many seats, 2 = few seats, 3 = standing room or worse.</summary>
	public static int DotsFor(OccupancyLevel level) =>
		level switch
		{
			OccupancyLevel.VeryLow => 1,
			OccupancyLevel.Low or OccupancyLevel.Medium => 2,
			OccupancyLevel.High or OccupancyLevel.Full or OccupancyLevel.Overloaded => 3,
			_ => 0
		};
}
