#if WINDOWS
using Microsoft.Maui.Handlers;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using WPath = Microsoft.UI.Xaml.Shapes.Path;

namespace DDjourneys.Controls;

/// <summary>
/// The Windows handler of <see cref="Icon"/> (and <see cref="OccupancyIndicator"/>): a plain XAML <c>Path</c> instead of
/// MAUI's shape handler, which gives every shape a UserControl with its own Win2D canvas (dozens per page). The path
/// data is the glyph's own markup, parsed by XAML into a new geometry per icon (one geometry cannot serve two paths),
/// scaled to the icon's size and shifted exactly as MAUI's shape would place it, so the icon looks the same.
/// </summary>
public sealed partial class IconHandler() : ViewHandler<Icon, WPath>(Mapper)
{
	private const double GridSize = 24;

	public static readonly IPropertyMapper<Icon, IconHandler> Mapper = new PropertyMapper<Icon, IconHandler>(ViewMapper)
	{
		[nameof(IShapeView.Shape)] = (handler, _) => handler.ApplyShape(),
		[nameof(IShapeView.Stroke)] = (handler, _) => handler.ApplyPaint(),
		[nameof(IShapeView.Fill)] = (handler, _) => handler.ApplyPaint(),
		[nameof(IShapeView.StrokeThickness)] = (handler, _) => handler.ApplyPaint(),
	};

	protected override WPath CreatePlatformView() =>
		new()
		{
			StrokeStartLineCap = PenLineCap.Round,
			StrokeEndLineCap = PenLineCap.Round,
			StrokeLineJoin = PenLineJoin.Round,
			IsHitTestVisible = false,
		};

	private void ApplyShape()
	{
		if (PlatformView is not { } path || VirtualView is not { } icon) return;

		double size = icon.WidthRequest;

		if (IconPaths.For(icon.Glyph) is not { } def || size <= 0)
		{
			path.Data = null;
			return;
		}

		if (XamlBindingHelper.ConvertValue(typeof(Geometry), def.Data) is not Geometry geometry)
		{
			path.Data = null;
			return;
		}

		// MAUI places a shape without stretch by moving its path into the bounds; the same move, measured on MAUI's own path.
		double scale = size / GridSize;
		PathF scaled = icon.GetPath();
		PathF placed = ((IShape)icon).PathForBounds(new Rect(0, 0, size, icon.HeightRequest > 0 ? icon.HeightRequest : size));
		PointF from = scaled.Count > 0 ? scaled[0] : default, to = placed.Count > 0 ? placed[0] : default;

		var transform = new TransformGroup();
		transform.Children.Add(new ScaleTransform { ScaleX = scale, ScaleY = scale });
		transform.Children.Add(new TranslateTransform { X = to.X - from.X, Y = to.Y - from.Y });
		geometry.Transform = transform;

		path.Data = geometry;
		ApplyPaint();
	}

	private void ApplyPaint()
	{
		if (PlatformView is not { } path || VirtualView is not { } icon) return;

		var shape = (IShapeView)icon;

		path.Stroke = shape.Stroke?.ToPlatform();
		path.Fill = shape.Fill?.ToPlatform();
		path.StrokeThickness = shape.StrokeThickness;
	}
}
#endif
