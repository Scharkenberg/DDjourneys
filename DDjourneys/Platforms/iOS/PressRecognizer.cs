using DDjourneys.Support;
using Foundation;
using UIKit;

namespace DDjourneys.Platforms.iOS;

/// <summary>
/// The pressed state on touch-down: the element dims while the finger rests on it and is itself again when the finger
/// lifts or starts to scroll, softly: a quick tap would else only flicker. It only watches: taps, scrolls and the system's back swipe go on beside it. Of nested
/// pressable elements only the innermost reacts. MAUI's pointer recognizer does not report touches on iOS.
/// </summary>
[Register("DDPressRecognizer")]
internal sealed class PressRecognizer : UILongPressGestureRecognizer
{
	private const double Dimmed = 0.6;
	private const double Slack = 10;

	/// <summary>Where the finger went down last on something that can be tapped, in the window.</summary>
	public static Point LastTouch { get; private set; }

	// Weak: the native view keeps the recognizer, and the recognizer must not keep the page.
	private readonly WeakReference<View> _view;
	private CoreGraphics.CGPoint _start;

	private PressRecognizer(View view)
		: base(static recognizer => ((PressRecognizer)recognizer).OnState())
	{
		_view = new WeakReference<View>(view);
		MinimumPressDuration = 0;
		CancelsTouchesInView = false;
		DelaysTouchesEnded = false;
		ShouldRecognizeSimultaneously = static (_, _) => true;
		ShouldReceiveTouch = static (recognizer, touch) => IsInnermost(recognizer.View, touch.View);
	}

	public static void Install(View view)
	{
		if (view.Handler?.PlatformView is not UIView native) return;

		if (native.GestureRecognizers?.Any(static r => r is PressRecognizer) == true) return;

		native.UserInteractionEnabled = true;
		native.AddGestureRecognizer(new PressRecognizer(view));
	}

	private static bool IsInnermost(UIView? own, UIView? touched)
	{
		for (UIView? view = touched; view is not null && !ReferenceEquals(view, own); view = view.Superview)
		{
			if (view is UIControl || view.GestureRecognizers?.Any(static r => r is PressRecognizer) == true) return false;
		}

		return true;
	}

	private void OnState()
	{
		if (View is not { } pressed || !_view.TryGetTarget(out View? view)) return;

		UIView native = GlassView.Dimmable(pressed);
		double full = ReferenceEquals(native, pressed) ? view.Opacity : 1;

		switch (State)
		{
			case UIGestureRecognizerState.Began:
				Perf.Tap(view.GetType().Name);
				_start = LocationInView(null);
				LastTouch = new Point(_start.X, _start.Y);
				native.Alpha = (nfloat)(full * Dimmed);
				break;

			case UIGestureRecognizerState.Changed:
				CoreGraphics.CGPoint now = LocationInView(null);

				if (Math.Abs(now.X - _start.X) > Slack || Math.Abs(now.Y - _start.Y) > Slack) Release();
				break;

			default:
				Release();
				break;
		}

		void Release()
		{
			if (native.Alpha == (nfloat)full) return;

			UIView.AnimateNotify(0.12, 0,
				UIViewAnimationOptions.AllowUserInteraction | UIViewAnimationOptions.BeginFromCurrentState | UIViewAnimationOptions.CurveEaseOut,
				() => native.Alpha = (nfloat)full, null);
		}
	}
}
