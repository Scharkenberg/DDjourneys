#if ANDROID || WINDOWS || IOS
using Microsoft.Maui.Handlers;
using Microsoft.Maui.Platform;
#if ANDROID
using Android.Graphics.Drawables;
using AColor = Android.Graphics.Color;
using APaint = Android.Graphics.Paint;
using PlatformView = Android.Views.View;
#elif IOS
using CoreAnimation;
using CoreGraphics;
using Foundation;
using UIKit;
using PlatformView = DDjourneys.Controls.PlainBox;
#else
using Microsoft.UI.Xaml.Media;
using WBrush = Microsoft.UI.Xaml.Media.Brush;
using WPath = Microsoft.UI.Xaml.Shapes.Path;
using PlatformView = Microsoft.UI.Xaml.Controls.Border;
#endif

namespace DDjourneys.Controls;

/// <summary>
/// The handler of every <see cref="BoxView"/> (hairlines, rails, occupancy dots, skeleton bars): a plain native view
/// with a coloured background instead of MAUI's drawn shape. MAUI's own handler makes a graphics view per box (Windows:
/// a UserControl with its own Win2D canvas; Android: a view whose drawing runs through managed code), so one board
/// made dozens of canvases. Here Android has a <c>GradientDrawable</c> (colour and corners, drawn natively) and
/// Windows a <c>Border</c>, iOS a view with a background colour; only a dotted <see cref="Rail"/> draws its dots (Android:
/// one small drawable, Windows: one path of circles, iOS: the view itself).
/// </summary>
public sealed partial class PlainBoxHandler() : ViewHandler<BoxView, PlatformView>(Mapper)
{
	/// <summary>
	/// Distance between two dots of a dotted rail. The dots of every piece stand on ONE grid, counted from the top of the
	/// scrolled content (or the page), so they go on in step across rows and next to the rings; a piece's own height
	/// never stretches them.
	/// </summary>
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
	private PlatformView? _content;
	private bool _placed;

	protected override PlatformView CreatePlatformView() => new(Context);

	protected override void DisconnectHandler(PlatformView platformView)
	{
		Place(platformView, false);
		base.DisconnectHandler(platformView);
	}

	/// <summary>Only a dotted rail listens to layout (every other box costs nothing per pass).</summary>
	private void Place(PlatformView view, bool dotted)
	{
		if (dotted == _placed) return;

		_placed = dotted;

		if (dotted)
		{
			view.LayoutChange += OnLayoutChange;
		}
		else
		{
			view.LayoutChange -= OnLayoutChange;
			Follow(null);
		}
	}

	// Only a dotted rail cares where it stands: its own layout, and the content it scrolls in (rows above it grow).
	private void OnLayoutChange(object? sender, PlatformView.LayoutChangeEventArgs e)
	{
		if (PlatformView?.Background is not Dots dots) return;

		int offset = 0;
		PlatformView view = PlatformView;

		while (view.Parent is PlatformView parent && !ReferenceEquals(view, _content))
		{
			offset += view.Top;

			if (parent is AndroidX.Core.Widget.NestedScrollView or Android.Widget.ScrollView)
			{
				Follow(view);
				break;
			}

			view = parent;
		}

		dots.SetOffset(offset);
	}

	private void Follow(PlatformView? content)
	{
		if (ReferenceEquals(content, _content)) return;

		if (_content is not null) _content.LayoutChange -= OnLayoutChange;

		_content = content;

		if (_content is not null) _content.LayoutChange += OnLayoutChange;
	}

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

		Place(view, box is Rail { IsDotted: true });

		if (box is Rail { IsDotted: true } rail)
		{
			if (view.Background is Dots dots)
			{
				dots.SetColor(native);
			}
			else
			{
				view.Background = new Dots(native, (float)Context.ToPixels(DotStep), rail.Ring);
				OnLayoutChange(null, null!);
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

	/// <summary>
	/// The dots of a walking rail: circles as wide as the view on a grid that starts above the view (<see cref="SetOffset"/>).
	/// A dot that straddles the view's edge is drawn by both pieces, each its half.
	/// </summary>
	private sealed class Dots : Drawable
	{
		private readonly APaint _paint = new(Android.Graphics.PaintFlags.AntiAlias);
		private readonly float _step;
		private readonly RailEnd _ring;
		private int _offset = -1;

		public Dots(AColor color, float step, RailEnd ring)
		{
			_ring = ring;
			_paint.Color = color;
			_step = Math.Max(1, step);
		}

		public void SetColor(AColor color)
		{
			_paint.Color = color;
			InvalidateSelf();
		}

		/// <summary>How far below the top of the content the view starts (pixels).</summary>
		public void SetOffset(int offset)
		{
			if (offset == _offset) return;

			_offset = offset;
			InvalidateSelf();
		}

		public override void Draw(Android.Graphics.Canvas canvas)
		{
			var bounds = Bounds;
			float width = bounds.Width(), height = bounds.Height();

			if (width <= 0 || height <= 0) return;

			// A view's background is not clipped to the view: dots above the top stood inside the ring.
			canvas.Save();
			canvas.ClipRect(bounds);

			float x = bounds.ExactCenterX(), radius = width / 2;

			// The first centre at or above the top on the shared grid (centres at half a step, one step, ...).
			float first = ((_step / 2) - (Math.Max(0, _offset) % _step)) % _step;

			if (first > radius) first -= _step;

			for (float y = first; y <= height + radius; y += _step)
			{
				if (Rail.Draws(_ring, y, height, radius)) canvas.DrawCircle(x, bounds.Top + y, radius, _paint);
			}

			canvas.Restore();
		}

		public override void SetAlpha(int alpha) => _paint.Alpha = alpha;

		public override void SetColorFilter(Android.Graphics.ColorFilter? colorFilter) => _paint.SetColorFilter(colorFilter);

		public override int Opacity => (int)Android.Graphics.Format.Translucent;
	}
#elif IOS
	protected override PlatformView CreatePlatformView() => new() { UserInteractionEnabled = false };

	private void Apply()
	{
		if (PlatformView is not { } view || VirtualView is not { } box) return;

		UIColor? color = (PaintOf(box) as SolidPaint)?.Color?.ToPlatform();

		if (box is Rail { IsDotted: true } rail)
		{
			view.BackgroundColor = UIColor.Clear;
			view.Dot(color, DotStep, rail.Ring);

			return;
		}

		view.Dot(null, DotStep);
		view.BackgroundColor = color ?? UIColor.Clear;

		CornerRadius corners = box.CornerRadius;
		CACornerMask round = 0;

		if (corners.TopLeft > 0) round |= CACornerMask.MinXMinYCorner;
		if (corners.TopRight > 0) round |= CACornerMask.MaxXMinYCorner;
		if (corners.BottomLeft > 0) round |= CACornerMask.MinXMaxYCorner;
		if (corners.BottomRight > 0) round |= CACornerMask.MaxXMaxYCorner;

		view.Layer.CornerRadius = (nfloat)Math.Max(Math.Max(corners.TopLeft, corners.TopRight), Math.Max(corners.BottomLeft, corners.BottomRight));
		view.Layer.MaskedCorners = round;
		// A view that draws itself (the dots) has its background painted into its picture: only a clip rounds that.
		view.Layer.MasksToBounds = round != 0;
	}
#else
	private Microsoft.UI.Xaml.UIElement? _content;
	private double _offset = double.NaN;
	private bool _placed;
	private bool _overlaps;

	protected override PlatformView CreatePlatformView() => new();

	protected override void DisconnectHandler(PlatformView platformView)
	{
		Place(platformView, false);
		Overlap(platformView, false);
		base.DisconnectHandler(platformView);
	}

	/// <summary>Only a dotted rail listens to layout (every other box costs nothing per pass).</summary>
	private void Place(PlatformView border, bool dotted)
	{
		if (dotted == _placed) return;

		_placed = dotted;
		_content = null;
		_offset = double.NaN;

		if (dotted)
		{
			border.LayoutUpdated += OnLayoutUpdated;
		}
		else
		{
			border.LayoutUpdated -= OnLayoutUpdated;
			border.Clip = null;
		}
	}

	// Any layout pass may move the rail (rows above it grow): place the dots again when its size or offset changed.
	private void OnLayoutUpdated(object? sender, object e)
	{
		if (PlatformView is { Child: WPath path } border) PlaceDots(border, path);
	}

	/// <summary>The top of the scrolled content (or the window's root) the rail stands in.</summary>
	private Microsoft.UI.Xaml.UIElement? ContentOf(PlatformView border)
	{
		if (_content is not null) return _content;

		Microsoft.UI.Xaml.DependencyObject? node = border, top = border;

		while ((node = VisualTreeHelper.GetParent(node)) is not null)
		{
			if (node is Microsoft.UI.Xaml.Controls.ScrollViewer { Content: Microsoft.UI.Xaml.UIElement content })
			{
				return _content = content;
			}

			top = node;
		}

		// Not in the tree yet: ask again on the next pass.
		return ReferenceEquals(top, border) ? null : top as Microsoft.UI.Xaml.UIElement;
	}

	private void Apply()
	{
		if (PlatformView is not { } border || VirtualView is not { } box) return;

		WBrush? brush = PaintOf(box)?.ToPlatform();

		Place(border, box is Rail { IsDotted: true });

		if (box is Rail { IsDotted: true })
		{
			Overlap(border, false);
			border.Background = null;
			border.CornerRadius = default;

			var path = border.Child as WPath ?? new WPath { IsHitTestVisible = false };

			path.Fill = brush;
			border.Child = path;
			_offset = double.NaN;
			PlaceDots(border, path);
			return;
		}

		border.Child = null;
		border.Background = brush;

		CornerRadius corners = box.CornerRadius;
		border.CornerRadius = new Microsoft.UI.Xaml.CornerRadius(corners.TopLeft, corners.TopRight, corners.BottomRight, corners.BottomLeft);

		Overlap(border, box is Rail);
	}

	/// <summary>
	/// A solid rail is drawn half a pixel longer at both ends: two pieces meeting at a fractional position (150 % scale)
	/// each covered half of the seam pixel, and a dark line crossed the rail at every row.
	/// </summary>
	private void Overlap(PlatformView border, bool rail)
	{
		if (rail == _overlaps) return;

		_overlaps = rail;

		if (rail)
		{
			border.SizeChanged += OnRailSized;
			Stretch(border);
		}
		else
		{
			border.SizeChanged -= OnRailSized;
			border.RenderTransform = null;
		}
	}

	private void OnRailSized(object sender, Microsoft.UI.Xaml.SizeChangedEventArgs e)
	{
		if (sender is PlatformView border) Stretch(border);
	}

	private static void Stretch(PlatformView border)
	{
		double height = border.ActualHeight;

		border.RenderTransform = height > 0 ? new ScaleTransform { ScaleY = (height + 1) / height, CenterY = height / 2 } : null;
	}

	/// <summary>
	/// Circles as wide as the rail on the shared grid (centres at half a step, one step and a half ... below the top of the
	/// content); the rail clips them, so a dot on the seam between two pieces is drawn half by each.
	/// </summary>
	private void PlaceDots(PlatformView border, WPath path)
	{
		double width = border.ActualWidth, height = border.ActualHeight;

		if (width <= 0 || height <= 0) return;

		double offset = 0;

		if (ContentOf(border) is { } content)
		{
			try { offset = border.TransformToVisual(content).TransformPoint(default).Y; }
			catch (ArgumentException) { offset = 0; }
		}

		offset = Math.Round(offset, 1);

		if (offset == _offset && border.Clip is { } clip && clip.Rect.Width == width && clip.Rect.Height == height) return;

		_offset = offset;
		border.Clip = new RectangleGeometry { Rect = new global::Windows.Foundation.Rect(0, 0, width, height) };

		double radius = width / 2;
		double first = ((DotStep / 2) - (Math.Max(0, offset) % DotStep)) % DotStep;

		if (first > radius) first -= DotStep;

		RailEnd ring = (VirtualView as Rail)?.Ring ?? RailEnd.None;
		var dots = new GeometryGroup();

		for (double y = first; y <= height + radius; y += DotStep)
		{
			if (Rail.Draws(ring, y, height, radius)) dots.Children.Add(new EllipseGeometry { Center = new global::Windows.Foundation.Point(radius, y), RadiusX = radius, RadiusY = radius });
		}

		path.Data = dots;
	}
#endif
}

#if IOS
/// <summary>The native view of a box on iOS. A dotted one draws its dots on the shared grid and follows the content it scrolls in.</summary>
[Register("DDPlainBox")]
public sealed class PlainBox : UIView
{
	private UIColor? _dots;
	private RailEnd _ring;
	private double _step = 1;
	private double _offset = double.NaN;
	private UIScrollView? _scroll;
	private IDisposable? _following;

	/// <summary>Dots of this colour, or none (null).</summary>
	public void Dot(UIColor? color, double step, RailEnd ring = RailEnd.None)
	{
		if (color is null && _dots is null) return;

		_ring = ring;
		_dots = color;
		_step = Math.Max(1, step);
		Opaque = false;
		ContentMode = UIViewContentMode.Redraw;
		Follow();
		SetNeedsDisplay();
	}

	public override void MovedToWindow()
	{
		base.MovedToWindow();
		Follow();
	}

	public override void LayoutSubviews()
	{
		base.LayoutSubviews();
		Place();
	}

	/// <summary>Rows above it may grow without this view hearing of it: the size of the scrolled content tells.</summary>
	private void Follow()
	{
		UIScrollView? scroll = null;

		if (_dots is not null && Window is not null)
		{
			UIView? view = Superview;

			while (view is not null and not UIScrollView) view = view.Superview;

			scroll = view as UIScrollView;
		}

		if (!ReferenceEquals(scroll, _scroll))
		{
			_following?.Dispose();
			_scroll = scroll;

			var self = new WeakReference<PlainBox>(this);
			_following = scroll?.AddObserver("contentSize", NSKeyValueObservingOptions.New,
				_ => { if (self.TryGetTarget(out PlainBox? box)) box.Place(); });
		}

		Place();
	}

	private void Place()
	{
		if (_dots is null || Window is null) return;

		// A scroll view's own coordinates are those of its content.
		double offset = Math.Round((double)ConvertPointToView(CGPoint.Empty, _scroll).Y, 1);

		if (offset == _offset) return;

		_offset = offset;
		SetNeedsDisplay();
	}

	public override void Draw(CGRect rect)
	{
		if (_dots is null || UIGraphics.GetCurrentContext() is not { } context) return;

		double width = Bounds.Width, height = Bounds.Height, radius = width / 2;

		// The first centre at or above the top on the shared grid (centres at half a step, one step and a half, ...).
		double first = ((_step / 2) - (Math.Max(0, double.IsNaN(_offset) ? 0 : _offset) % _step)) % _step;

		if (first > radius) first -= _step;

		context.SetFillColor(_dots.CGColor);

		for (double y = first; y <= height + radius; y += _step)
		{
			if (Rail.Draws(_ring, y, height, radius)) context.FillEllipseInRect(new CGRect(0, y - radius, width, width));
		}
	}
}
#endif
#endif
