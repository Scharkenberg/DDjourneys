using CoreAnimation;
using DDjourneys.Support;
using Microsoft.Maui.Controls.Shapes;
using Microsoft.Maui.Handlers;
using Microsoft.Maui.Platform;
using UIKit;

namespace DDjourneys.Platforms.iOS;

/// <summary>
/// Cards, rows and chips drawn by Core Animation from colour, corner and line. MAUI paints every <see cref="Border"/> in
/// managed code into a bitmap of its own and cuts its content with a shape mask (an offscreen pass per border and frame).
/// It still does that for what a layer cannot draw: unequal corners, dashes, gradients, and the glass panels, whose
/// content is cut but not the glass.
/// </summary>
internal static class PlainBorder
{
	private const string Drawn = "DDDrawn";

	public static void Install()
	{
		foreach (string key in (string[])[nameof(IView.Background), nameof(IBorderStroke.Shape), nameof(IStroke.Stroke),
			nameof(IStroke.StrokeThickness), nameof(IStroke.StrokeDashPattern)])
		{
			BorderHandler.Mapper.ModifyMapping(key, static (handler, view, _) => Paint(handler, view));
		}
	}

	private static void Paint(IBorderHandler handler, IBorderView view)
	{
		Microsoft.Maui.Platform.ContentView native = handler.PlatformView;

		// Without a size nothing is seen, and the first one asks for the shape (BorderHandler.PlatformArrange).
		if (native.Bounds.IsEmpty || view is not Border border) return;

		CALayer layer = native.Layer;
		GlassKind glass = Glass.GetKind(border);

		if (glass is GlassKind.Panel or GlassKind.Sheet || view.StrokeDashPattern is { Length: > 0 }
			|| view.Background is not (null or SolidPaint) || view.Stroke is not (null or SolidPaint) || RadiusOf(border) is not { } radius)
		{
			layer.Name = Drawn;
			layer.CornerRadius = 0;
			layer.BorderWidth = 0;
			native.ClipsToBounds = false;
			BorderHandler.MapBackground(handler, view);

			return;
		}

		// A recycled chip may have been a drawn one.
		if (layer.Name == Drawn)
		{
			layer.Name = null;
			layer.Sublayers?.OfType<MauiCALayer>().FirstOrDefault()?.RemoveFromSuperLayer();
		}

		double most = Math.Min(native.Bounds.Width, native.Bounds.Height) / 2;

		native.BackgroundColor = (view.Background as SolidPaint)?.Color?.ToPlatform();
		layer.CornerRadius = (nfloat)Math.Min(radius, most);
		layer.CornerCurve = radius < most ? CACornerCurve.Continuous : CACornerCurve.Circular;
		layer.BorderColor = (view.Stroke as SolidPaint)?.Color?.ToPlatform().CGColor;
		layer.BorderWidth = view.Stroke is null ? 0 : (nfloat)view.StrokeThickness;

		// Only content without a margin of its own reaches the corners.
		native.ClipsToBounds = glass == GlassKind.None && radius > 0 && border.Padding.HorizontalThickness == 0;
	}

	/// <summary>The one radius of all corners; null when a layer cannot draw the shape.</summary>
	private static double? RadiusOf(Border border) => border.StrokeShape switch
	{
		null or Rectangle => 0,
		RoundRectangle { CornerRadius: var c } when c.TopLeft == c.TopRight && c.TopLeft == c.BottomLeft && c.TopLeft == c.BottomRight => c.TopLeft,
		_ => null
	};
}
