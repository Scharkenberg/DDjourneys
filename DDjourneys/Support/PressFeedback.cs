#if ANDROID
using Android.Content.Res;
using Android.Graphics.Drawables;
using Microsoft.Maui.Platform;
using AView = Android.Views.View;
#endif
using Microsoft.Maui.Controls.Shapes;

namespace DDjourneys.Support;

/// <summary>
/// The pressed state of everything tappable, shown on touch-DOWN (a tap is raised only when the finger lifts).
/// Android: a native ripple in the view's foreground, driven from the platform view's touch events, so it is drawn by
/// the render thread even while the UI thread builds the next page, and a scroll that takes the gesture cancels it.
/// iOS: the element dims under the finger (<c>PressRecognizer</c>). Windows: the pointer light gets stronger under the press (<see cref="PointerLight.Press"/>), or the element dims
/// for as long as it is held. Nothing is animated by managed code.
/// </summary>
public static class PressFeedback
{
	/// <summary>Gives <paramref name="view"/> a pressed state; <paramref name="round"/> masks it as a circle (icons).</summary>
	public static void Attach(View view, bool round = false)
	{
#if ANDROID
		view.HandlerChanged += (_, _) => Install(view, round);
		Install(view, round);
#elif IOS
		view.HandlerChanged += (_, _) => Platforms.iOS.PressRecognizer.Install(view);
		Platforms.iOS.PressRecognizer.Install(view);
#else
		view.HandlerChanged += (_, _) => Platforms.Windows.KeyPress.Install(view);

		var pointer = new PointerGestureRecognizer();

		pointer.PointerPressed += (_, _) =>
		{
			Perf.Tap(view.GetType().Name);

			if (!PointerLight.Press(view, true))
			{
				view.Opacity = 0.7;
			}
		};

		void Release(object? sender, PointerEventArgs e)
		{
			if (!PointerLight.Press(view, false))
			{
				view.Opacity = 1;
			}
		}

		pointer.PointerReleased += Release;
		pointer.PointerExited += Release;
		view.GestureRecognizers.Add(pointer);
#endif
	}

	/// <summary>
	/// What was tapped goes out of sight, or its page asks something else (the start search asks for the destination): its
	/// ripple would play on there, or play when it shows again. A fresh ripple, because one that was never drawn (a quick
	/// tap) stays waiting in the old one, whatever is ended.
	/// </summary>
	public static void Settle()
	{
#if ANDROID
		if (_last?.TryGetTarget(out AView? native) != true || native is null || native.Handle == IntPtr.Zero) return;

		_last = null;
		native.Pressed = false;

		if (native.Foreground is RippleDrawable ripple) native.Foreground = ripple.GetConstantState()?.NewDrawable(native.Resources);
#endif
	}

#if ANDROID
	/// <summary>What was pressed last.</summary>
	private static WeakReference<AView>? _last;

	private static void Install(View view, bool round)
	{
		if (view.Handler?.PlatformView is not AView native || native.Foreground is RippleDrawable) return;

		float density = native.Resources?.DisplayMetrics?.Density ?? 1;
		var mask = new GradientDrawable();

		mask.SetColor(global::Android.Graphics.Color.White);

		if (round)
		{
			mask.SetShape(ShapeType.Oval);
		}
		else if (view is Border { StrokeShape: RoundRectangle shape })
		{
			mask.SetCornerRadius((float)(shape.CornerRadius.TopLeft * density));
		}

		native.Foreground = new RippleDrawable(Tint(), null, mask);

		native.Touch += (sender, e) =>
		{
			if (sender is AView pressed && e.Event is { } motion)
			{
				switch (motion.ActionMasked)
				{
					case global::Android.Views.MotionEventActions.Down:
						Perf.Tap(view.GetType().Name);

						// The palette of this moment (a theme change needs no subscription).
						(pressed.Foreground as RippleDrawable)?.SetColor(Tint());
						pressed.DrawableHotspotChanged(motion.GetX(), motion.GetY());
						pressed.Pressed = true;
						_last = new(pressed);
						break;

					case global::Android.Views.MotionEventActions.Up:
					case global::Android.Views.MotionEventActions.Cancel:
						pressed.Pressed = false;
						break;
				}
			}

			// MAUI's gesture handler on the same event decides whether the touch is consumed (it subscribes for any
			// recognizer but a pointer one). Without one, the touch goes on to the parent as if nobody listened.
			if (!view.GestureRecognizers.Any(static r => r is not PointerGestureRecognizer))
			{
				e.Handled = false;
			}
		};
	}

	private static ColorStateList Tint() =>
		ColorStateList.ValueOf(Theme.ColorOf("Ink", Colors.Black).WithAlpha(0.12f).ToPlatform());
#endif
}
