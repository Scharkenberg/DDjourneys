using DDjourneys.Core.Diagnostics;
using System.Runtime.CompilerServices;

namespace DDjourneys.Support;

/// <summary>
/// A soft light under the mouse pointer on desktop. The light is an overlay that lies ABOVE the content of the element
/// (an input-transparent box with a radial gradient), so it shows on cards whose rows and fields cover their own
/// background, which a background gradient never did. The overlay is put in place just before the element gets its
/// native view (<see cref="Element.HandlerChanging"/>): to a <see cref="Grid"/> as one more child spanning all cells,
/// to a <see cref="Border"/> by putting its content and the overlay into one grid. Never later: moving live content into
/// a new parent on hover broke the layout of cards on Windows (stale measures, flicker). Other layouts are left alone.
/// Nothing happens on touch devices or while animations are off.
/// <para><c>support:PointerLight.Enabled="True"</c>; Cards get it from their style, <c>Motion.Feedback</c> elements with it (and a
/// stronger light while pressed, <see cref="Press"/>).</para>
/// </summary>
public static class PointerLight
{
	/// <summary>Opacity of the light at its centre: a card is lit softly, something pressable more.</summary>
	private const double SurfaceGlow = 0.10;

	private const double ControlGlow = 0.18;

	/// <summary>Radius of the light relative to the element (the gradient is relative to its bounds).</summary>
	private const double Radius = 0.75;

	private const long MinimumStepMilliseconds = 16;

	private static readonly ConditionalWeakTable<View, LightState> States = [];

	public static readonly BindableProperty EnabledProperty =
		BindableProperty.CreateAttached("Enabled", typeof(bool), typeof(PointerLight), false, propertyChanged: OnEnabledChanged);

	public static bool GetEnabled(BindableObject view) => (bool)view.GetValue(EnabledProperty);

	public static void SetEnabled(BindableObject view, bool value) => view.SetValue(EnabledProperty, value);

	// Asked once: every card and pressable element asks, and on Android each answer reads the configuration.
	private static bool? _hasPointer;

	private static bool HasPointer => _hasPointer ??= OperatingSystem.IsWindows() || DeviceInfo.Idiom == DeviceIdiom.Desktop;

	private static void OnEnabledChanged(BindableObject bindable, object oldValue, object newValue)
	{
		if (bindable is not View view
			|| newValue is not true
			|| oldValue is true
			|| !HasPointer
			|| view is not (Border or Grid)
			|| States.TryGetValue(view, out _))
		{
			return;
		}

		var state = new LightState(view is Border ? SurfaceGlow : ControlGlow);

		States.Add(view, state);

		if (view.Handler is null)
		{
			view.HandlerChanging += OnHandlerChanging;
		}
		else
		{
			// Already on screen: no overlay rather than a live re-parenting.
			state.Blocked = true;
		}

		var pointer = new PointerGestureRecognizer();

		pointer.PointerEntered += (_, args) => Shine(view, state, args);
		pointer.PointerMoved += (_, args) => Shine(view, state, args);
		pointer.PointerExited += (_, _) => Dim(state);

		view.GestureRecognizers.Add(pointer);
	}

	/// <summary>
	/// The pressed state on desktop: the light under the pointer gets stronger while the button is held. False when the
	/// element has no light (the caller dims it instead).
	/// </summary>
	public static bool Press(View view, bool pressed)
	{
		if (!States.TryGetValue(view, out LightState? state) || OverlayOf(state) is not { } overlay) return false;

		state.Pressed = pressed;

		if (pressed || overlay.IsVisible)
		{
			Paint(state, overlay);
		}

		return true;
	}

	private static void OnHandlerChanging(object? sender, HandlerChangingEventArgs e)
	{
		if (sender is not View view || e.NewHandler is null || !States.TryGetValue(view, out LightState? state))
		{
			return;
		}

		view.HandlerChanging -= OnHandlerChanging;
		Install(view, state);
	}

	/// <summary>
	/// Before the native view exists: a border's content goes into a host grid now (moving live content later broke
	/// cards on Windows); the overlay itself is made on the first pointer entry (<see cref="OverlayOf"/>), so cards the
	/// mouse never touches carry no extra view.
	/// </summary>
	private static void Install(View view, LightState state)
	{
		if (state.Host is not null || state.Blocked) return;

		switch (view)
		{
			case Grid grid:
				state.Host = grid;
				break;

			case Border border:
				{
					var host = new Grid();
					View? content = border.Content;

					border.Content = null;

					if (content is not null)
					{
						host.Children.Add(content);
					}

					border.Content = host;
					state.Host = host;
				}

				break;
		}
	}

	/// <summary>The overlay, added to the host on first use: one more child of a grid that is already laid out moves nothing.</summary>
	private static BoxView? OverlayOf(LightState state)
	{
		if (state.Overlay is { } existing) return existing;
		if (state.Host is not { } host) return null;

		var overlay =
			new BoxView
			{
				InputTransparent = true,
				IsVisible = false,
				Color = Colors.Transparent,
				HorizontalOptions = LayoutOptions.Fill,
				VerticalOptions = LayoutOptions.Fill
			};

		Grid.SetRowSpan(overlay, Math.Max(1, host.RowDefinitions.Count));
		Grid.SetColumnSpan(overlay, Math.Max(1, host.ColumnDefinitions.Count));
		host.Children.Add(overlay);

		return state.Overlay = overlay;
	}

	private static void Shine(View view, LightState state, PointerEventArgs args)
	{
		if (!Motion.Enabled) return;

		long now = Environment.TickCount64;

		if (now - state.LastTicks < MinimumStepMilliseconds
			|| view.Width <= 0
			|| view.Height <= 0
			|| args.GetPosition(view) is not { } position)
		{
			return;
		}

		try
		{
			state.LastTicks = now;

			if (OverlayOf(state) is not { } overlay) return;

			state.At = new Point(Math.Clamp(position.X / view.Width, 0, 1), Math.Clamp(position.Y / view.Height, 0, 1));
			Paint(state, overlay);
		}
		catch (Exception ex) { DiagnosticLog.Write($"Pointer light skipped: {ex.Message}"); }
	}

	private static void Paint(LightState state, BoxView overlay)
	{
		Color glow = Theme.IsDark ? Colors.White : Theme.ColorOf("Accent", Colors.White);
		double strength = state.Pressed ? Math.Min(0.5, state.Glow * 2.2) : state.Glow;

		overlay.Background =
			new RadialGradientBrush(
				[
					new GradientStop(glow.WithAlpha((float)strength), 0f),
					new GradientStop(glow.WithAlpha((float)(strength * 0.35)), 0.5f),
					new GradientStop(glow.WithAlpha(0f), 1f)],
				state.At,
				Radius);

		overlay.IsVisible = true;
	}

	private static void Dim(LightState state)
	{
		state.Pressed = false;

		if (state.Overlay is { } overlay)
		{
			overlay.IsVisible = false;
		}
	}

	private sealed class LightState(double glow)
	{
		public double Glow { get; } = glow;

		public BoxView? Overlay { get; set; }

		/// <summary>The grid the overlay goes into: the element itself, or the host grid inside a border.</summary>
		public Grid? Host { get; set; }

		/// <summary>Enabled after the element was on screen: it gets no overlay.</summary>
		public bool Blocked { get; set; }

		public long LastTicks { get; set; }

		/// <summary>Where the pointer was last, relative to the element (0..1).</summary>
		public Point At { get; set; } = new(0.5, 0.5);

		public bool Pressed { get; set; }
	}
}
