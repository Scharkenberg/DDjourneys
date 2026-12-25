using System.Numerics;
using DDjourneys.Core.Diagnostics;
using Shapes = Microsoft.Maui.Controls.Shapes;

namespace DDjourneys.Controls;

/// <summary>
/// A vector icon from the app's own set. The geometry is drawn on a 24x24 grid and scaled from its
/// top-left corner, so an icon is identical at every size (stroke included) on every platform, and
/// its colour is an ordinary bindable value that follows the theme. The icon IS the shape: one
/// native view (before, a ContentView and a Grid wrapped the path only to scale it).
/// </summary>
public sealed partial class Icon : Shapes.Shape
{
	private const double GridSize = 24;
	private const double Thickness = 2;

	public static readonly BindableProperty GlyphProperty = BindableProperty.Create(nameof(Glyph),
		typeof(IconGlyph), typeof(Icon), IconGlyph.None, propertyChanged: OnGlyphChanged);

	public static readonly BindableProperty ColorProperty = BindableProperty.Create(nameof(Color),
		typeof(Color), typeof(Icon), null, propertyChanged: OnPaintChanged);

	public static readonly BindableProperty SizeProperty = BindableProperty.Create(nameof(Size),
		typeof(double), typeof(Icon), 22d, propertyChanged: OnSizeChanged);

	// Follows a type-scale token only to hear when the app's own text size changes.
	private static readonly BindableProperty TextStepProperty = BindableProperty.Create("TextStep",
		typeof(double), typeof(Icon), 0d, propertyChanged: OnSizeChanged);

	private Shapes.Geometry? _geometry;
	private float _scale = 1;

	public Icon()
	{
		StrokeLineCap = Shapes.PenLineCap.Round;
		StrokeLineJoin = Shapes.PenLineJoin.Round;
		HorizontalOptions = LayoutOptions.Center;
		VerticalOptions = LayoutOptions.Center;

		// Decoration: the control that holds the icon carries the description, a screen reader skips this.
		AutomationProperties.SetIsInAccessibleTree(this, false);

		ApplySize();
		ApplyGlyph();
		SetDynamicResource(TextStepProperty, "FontBody");
	}

	/// <summary>Which icon to draw.</summary>
	public IconGlyph Glyph
	{
		get => (IconGlyph)GetValue(GlyphProperty);
		set => SetValue(GlyphProperty, value);
	}

	/// <summary>Ink of the icon; defaults to the body text colour of the theme.</summary>
	public Color? Color { get => (Color?)GetValue(ColorProperty); set => SetValue(ColorProperty, value); }

	/// <summary>Edge length in device-independent units.</summary>
	public double Size { get => (double)GetValue(SizeProperty); set => SetValue(SizeProperty, value); }

	private static void OnGlyphChanged(BindableObject bindable, object? oldValue, object? newValue) =>
		((Icon)bindable).ApplyGlyph();

	private static void OnPaintChanged(BindableObject bindable, object? oldValue, object? newValue) =>
		((Icon)bindable).ApplyPaint();

	private static void OnSizeChanged(BindableObject bindable, object? oldValue, object? newValue) =>
		((Icon)bindable).ApplySize();

	private void ApplySize()
	{
		// Icons next to text grow with the OS text size and the app's own (up to 1.6x; a bigger icon would break rows).
		double scale = DDjourneys.Support.SystemAccessibility.TextScale * DDjourneys.Support.Theme.TextFactor;
		double size = Math.Max(1, Size) * Math.Clamp(scale, 1, 1.6);

		WidthRequest = size;
		HeightRequest = size;

		// The geometry and its stroke scale together, as the old render transform did.
		_scale = (float)(size / GridSize);
		StrokeThickness = Thickness * _scale;
		Handler?.UpdateValue(nameof(IShapeView.Shape));
	}

	/// <summary>The glyph's 24-unit path, scaled to the icon's size (a new path per call: the platform moves it into the bounds).</summary>
	public override PathF GetPath()
	{
		var path = new PathF();

		if (_geometry is { } geometry)
		{
			geometry.AppendPath(path);
			path.Transform(Matrix3x2.CreateScale(_scale));
		}

		return path;
	}

	private void ApplyGlyph()
	{
		IconDef? def = IconPaths.For(Glyph);

		if (def is null)
		{
			// Nothing to draw; the control keeps its box so layouts do not jump.
			_geometry = null;
			Handler?.UpdateValue(nameof(IShapeView.Shape));
			return;
		}

		try
		{
			_geometry = Parse(def.Data);
		}
		catch (Exception ex)
		{
			// A broken path must never take the page down with it.
			DiagnosticLog.Write($"Icon '{Glyph}' failed to parse: {ex.Message}");

			_geometry = null;
			Handler?.UpdateValue(nameof(IShapeView.Shape));
			return;
		}

		Handler?.UpdateValue(nameof(IShapeView.Shape));
		ApplyPaint();
	}

	private void ApplyPaint()
	{
		if (IconPaths.For(Glyph) is not { } def) return;

		RemoveDynamicResource(Shapes.Shape.StrokeProperty);
		RemoveDynamicResource(Shapes.Shape.FillProperty);

		if (Color is { } color)
		{
			var brush = new SolidColorBrush(color);

			Stroke = brush;
			Fill = def.Filled ? brush : Brush.Transparent;
		}
		else
		{
			Fill = Brush.Transparent;
			SetDynamicResource(Shapes.Shape.StrokeProperty, "InkBrush");

			if (def.Filled)
			{
				SetDynamicResource(Shapes.Shape.FillProperty, "InkBrush");
			}
		}
	}

	// Parsed once per path data, shared by every icon of the same glyph (dozens per page, per row).
	private static readonly Lock GeometryGate = new();
	private static readonly Dictionary<string, Shapes.Geometry> Geometries = new(StringComparer.Ordinal);

	private static Shapes.Geometry? Parse(string data)
	{
		lock (GeometryGate)
		{
			if (Geometries.GetValueOrDefault(data) is { } cached) return cached;

			if (new Shapes.PathGeometryConverter().ConvertFromInvariantString(data) is Shapes.Geometry parsed)
			{
				Geometries[data] = parsed;
				return parsed;
			}

			return null;
		}
	}
}
