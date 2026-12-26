#if ANDROID || WINDOWS
using Microsoft.Maui.Handlers;
using Microsoft.Maui.Platform;
#if ANDROID
using Android.Graphics.Drawables;
using AColor = Android.Graphics.Color;
using APaint = Android.Graphics.Paint;
using PlatformView = Android.Views.View;
#else
using Microsoft.UI.Xaml.Media;
using WBrush = Microsoft.UI.Xaml.Media.Brush;
using WLine = Microsoft.UI.Xaml.Shapes.Line;
using PlatformView = Microsoft.UI.Xaml.Controls.Border;
#endif

namespace DDjourneys.Controls;

/// <summary>
/// The handler of every <see cref="BoxView"/> (hairlines, rails, occupancy dots, skeleton bars): a plain native view
/// with a coloured background instead of MAUI's drawn shape. MAUI's own handler makes a graphics view per box (Windows:
/// a UserControl with its own Win2D canvas; Android: a view whose drawing runs through managed code), so one board
/// made dozens of canvases. Here Android has a <see cref="GradientDrawable"/> (colour and corners, drawn natively) and
/// Windows a <c>Border</c>; only a dotted <see cref="Rail"/> draws its dots (Android: one small drawable, Windows: one
/// dashed line with round caps).
/// </summary>
public sealed partial class PlainBoxHandler() : ViewHandler<BoxView, PlatformView>(Mapper)
{
	/// <summary>Distance between two dots of a dotted rail; the dots are spread evenly over the height.</summary>
	private const double DotStep = 9;

	// BoxView announces Color, Fill, Background, BackgroundColor and CornerRadius as a change of its Shape.
	public static readonly IPropertyMapper<BoxView, PlainBoxHandler> Mapper =
		new PropertyMapper<BoxView, PlainBoxHandler>(ViewMapper)
		{
			[nameof(IShapeView.Shape)] = MapPaint,
			[nameof(IShapeView.Fill)] = MapPaint,
			[nameof(IView.Background)] = MapPaint,
		};

	private static void MapPaint(PlainBoxHandler handler, BoxView box) => handler.Apply();

	public override Size GetDesiredSize(double widthConstraint, double heightConstraint)
	{
		// As MAUI's shape handler: a box without a size request asks for nothing.
		// (IView's Width is the request, NaN without one; BoxView's own Width is the size it got and never NaN.)
		var size = base.GetDesiredSize(widthConstraint, heightConstraint);
		IView view = VirtualView;

		if (double.IsNaN(view.Width)) size.Width = 0;
		if (double.IsNaN(view.Height)) size.Height = 0;

		return size;
	}

	/// <summary>The box's colour, or its background brush when it has no colour of its own (the pointer light's overlay).</summary>
	private static Paint? PaintOf(BoxView box)
	{
		Paint? fill = ((IShapeView)box).Fill;

		if (fill is SolidPaint { Color: { Alpha: > 0 } } or LinearGradientPaint or RadialGradientPaint) return fill;

		return Microsoft.Maui.Controls.Brush.IsNullOrEmpty(box.Background) ? fill : box.Background;
	}

#if ANDROID
	protected override PlatformView CreatePlatformView() => new(Context);

	private void Apply()
	{
		if (PlatformView is not { } view || VirtualView is not { } box) return;

		var paint = PaintOf(box);

		if (paint is not null and not SolidPaint)
		{
			// A gradient (the pointer light's kind of brush): MAUI's own drawable.
			view.Background = paint.ToDrawable(Context);
			return;
		}

		if ((paint as SolidPaint)?.Color is not { } color)
		{
			view.Background = null;
			return;
		}

		AColor native = color.ToPlatform();

		if (box is Rail { IsDotted: true })
		{
			if (view.Background is Dots dots)
			{
				dots.SetColor(native);
			}
			else
			{
				view.Background = new Dots(native, (float)Context.ToPixels(DotStep));
			}

			return;
		}

		var fill = view.Background as GradientDrawable ?? new GradientDrawable();
		fill.SetColor(native);

		CornerRadius corners = box.CornerRadius;

		if (corners == default)
		{
			fill.SetCornerRadius(0);
		}
		else
		{
			float tl = (float)Context.ToPixels(corners.TopLeft), tr = (float)Context.ToPixels(corners.TopRight);
			float br = (float)Context.ToPixels(corners.BottomRight), bl = (float)Context.ToPixels(corners.BottomLeft);
			fill.SetCornerRadii([tl, tl, tr, tr, br, br, bl, bl]);
		}

		if (!ReferenceEquals(view.Background, fill)) view.Background = fill;
	}

	/// <summary>The dots of a walking rail: circles as wide as the view, spread evenly over its height.</summary>
	private sealed class Dots : Drawable
	{
		private readonly APaint _paint = new(Android.Graphics.PaintFlags.AntiAlias);
		private readonly float _step;

		public Dots(AColor color, float step)
		{
			_paint.Color = color;
			_step = Math.Max(1, step);
		}

		public void SetColor(AColor color)
		{
			_paint.Color = color;
			InvalidateSelf();
		}

		public override void Draw(Android.Graphics.Canvas canvas)
		{
			var bounds = Bounds;
			float width = bounds.Width(), height = bounds.Height();

			if (width <= 0 || height <= 0) return;

			int count = Math.Max(1, (int)Math.Round(height / _step));
			float step = height / count, x = bounds.ExactCenterX(), radius = width / 2;

			for (int i = 0; i < count; i++)
			{
				canvas.DrawCircle(x, bounds.Top + ((i + 0.5f) * step), radius, _paint);
			}
		}

		public override void SetAlpha(int alpha) => _paint.Alpha = alpha;

		public override void SetColorFilter(Android.Graphics.ColorFilter? colorFilter) => _paint.SetColorFilter(colorFilter);

		public override int Opacity => (int)Android.Graphics.Format.Translucent;
	}
#else
	protected override PlatformView CreatePlatformView() => new();

	protected override void ConnectHandler(PlatformView platformView)
	{
		base.ConnectHandler(platformView);
		platformView.SizeChanged += OnSizeChanged;
	}

	protected override void DisconnectHandler(PlatformView platformView)
	{
		platformView.SizeChanged -= OnSizeChanged;
		base.DisconnectHandler(platformView);
	}

	private void OnSizeChanged(object sender, Microsoft.UI.Xaml.SizeChangedEventArgs e)
	{
		if (PlatformView?.Child is WLine line) PlaceDots(line);
	}

	private void Apply()
	{
		if (PlatformView is not { } border || VirtualView is not { } box) return;

		WBrush? brush = PaintOf(box)?.ToPlatform();

		if (box is Rail { IsDotted: true })
		{
			border.Background = null;
			border.CornerRadius = default;

			var line = border.Child as WLine ?? new WLine
			{
				StrokeStartLineCap = PenLineCap.Round,
				StrokeEndLineCap = PenLineCap.Round,
				StrokeDashCap = PenLineCap.Round,
				IsHitTestVisible = false,
			};

			line.Stroke = brush;
			border.Child = line;
			PlaceDots(line);
			return;
		}

		border.Child = null;
		border.Background = brush;

		CornerRadius corners = box.CornerRadius;
		border.CornerRadius = new Microsoft.UI.Xaml.CornerRadius(corners.TopLeft, corners.TopRight, corners.BottomRight, corners.BottomLeft);
	}

	/// <summary>One line down the middle whose zero-length dashes with round caps are the dots.</summary>
	private void PlaceDots(WLine line)
	{
		if (PlatformView is not { } border) return;

		double width = border.ActualWidth, height = border.ActualHeight;

		if (width <= 0 || height <= 0) return;

		int count = Math.Max(1, (int)Math.Round(height / DotStep));
		double step = height / count;

		line.StrokeThickness = width;
		line.X1 = line.X2 = width / 2;
		line.Y1 = step / 2;
		line.Y2 = height - (step / 2) + 0.01;

		// Dash lengths are in multiples of the thickness: a dot, then the gap to the next one's centre.
		line.StrokeDashArray = [0, step / width];
	}
#endif
}
#endif
