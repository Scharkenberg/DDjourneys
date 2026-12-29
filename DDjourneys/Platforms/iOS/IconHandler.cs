using CoreAnimation;
using CoreGraphics;
using DDjourneys.Controls;
using Foundation;
using Microsoft.Maui.Graphics.Platform;
using Microsoft.Maui.Handlers;
using Microsoft.Maui.Platform;
using ObjCRuntime;
using UIKit;

namespace DDjourneys.Platforms.iOS;

/// <summary>
/// The iOS handler of <see cref="Icon"/> (and <see cref="OccupancyIndicator"/>): one shape layer that Core Animation draws,
/// instead of MAUI's shape view, whose every icon is drawn by managed code into a bitmap of its own (dozens per page).
/// </summary>
internal sealed class IconHandler() : ViewHandler<Icon, IconView>(IconMapper)
{
	private static readonly IPropertyMapper<Icon, IconHandler> IconMapper = new PropertyMapper<Icon, IconHandler>(ViewMapper)
	{
		[nameof(IShapeView.Shape)] = (handler, _) => handler.ApplyShape(),
		[nameof(IShapeView.Stroke)] = (handler, _) => handler.ApplyPaint(),
		[nameof(IShapeView.Fill)] = (handler, _) => handler.ApplyPaint(),
		[nameof(IShapeView.StrokeThickness)] = (handler, _) => handler.ApplyPaint(),
	};

	// A page shows the same few glyphs dozens of times; the stroke scales with the size, so the size says it all.
	private static readonly Dictionary<(IconGlyph Glyph, double Width, double Height), CGPath?> Paths = [];

	protected override IconView CreatePlatformView() => new() { UserInteractionEnabled = false, BackgroundColor = UIColor.Clear };

	private void ApplyShape()
	{
		if (PlatformView is not { } view || VirtualView is not { } icon) return;

		double width = icon.WidthRequest, height = icon.HeightRequest > 0 ? icon.HeightRequest : width;

		if (width <= 0 || IconPaths.For(icon.Glyph) is null)
		{
			view.Shape.Path = null;

			return;
		}

		if (!Paths.TryGetValue((icon.Glyph, width, height), out CGPath? path))
		{
			path = ((IShape)icon).PathForBounds(new Rect(0, 0, width, height)).AsCGPath();
			Paths[(icon.Glyph, width, height)] = path;
		}

		view.Shape.Path = path;
	}

	private void ApplyPaint()
	{
		if (PlatformView is not { } view || VirtualView is not { } icon) return;

		var shape = (IShapeView)icon;

		view.Shape.StrokeColor = (shape.Stroke as SolidPaint)?.Color?.ToPlatform().CGColor;
		view.Shape.FillColor = (shape.Fill as SolidPaint)?.Color?.ToPlatform().CGColor;
		view.Shape.LineWidth = (nfloat)shape.StrokeThickness;
	}
}

/// <summary>A view whose own layer is the shape.</summary>
[Register("DDIconView")]
internal sealed class IconView : UIView
{
	public IconView()
	{
		Shape.LineCap = CAShapeLayer.CapRound;
		Shape.LineJoin = CAShapeLayer.JoinRound;
	}

	public CAShapeLayer Shape => (CAShapeLayer)Layer;

	[Export("layerClass")]
	public static Class LayerClass() => new(typeof(CAShapeLayer));
}
