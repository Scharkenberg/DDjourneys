namespace DDjourneys.Support;

/// <summary>Where a fold or hinge divides a frame: its offset from the frame's left (vertical) or top (horizontal) edge and its width.</summary>
internal readonly record struct FoldLayout(bool Vertical, double Offset, double Gap)
{
	public static FoldLayout None { get; } = new(false, -1, 0);

	public bool Exists => Offset >= 0;
}

/// <summary>
/// The fold of the display the window lies on, asked of the system itself: Jetpack WindowManager on Android
/// (<c>Platforms/Android/FoldWatcher</c>), the reserved division regions of iOS 27.1 (iPhone Duo). Windows names none.
/// MAUI's TwoPaneView is not used: it does not tell a flat foldable from a half open one, so one that was merely turned
/// sideways was split into an upper and a lower half, and its published iOS build knows no folds.
/// </summary>
internal static class Folds
{
#if ANDROID || IOS
	/// <summary>A side narrower or lower than this holds no pane: a window that only just reaches over the fold is not divided.</summary>
	private const double LeastSide = 240;

	/// <summary>The fold came, went or changed its posture. Raised on the UI thread.</summary>
	public static event EventHandler? Changed;
#endif

#if ANDROID
	private static (Android.Graphics.Rect Bounds, bool Separates)? _fold;

	/// <summary>Whether a frame has to look for a fold at all.</summary>
	public static bool Possible => _fold is not null;

	/// <summary>What the system reports for the window (in its pixels), or null.</summary>
	public static void Report((Android.Graphics.Rect Bounds, bool Separates)? fold)
	{
		_fold = fold;
		Changed?.Invoke(null, EventArgs.Empty);
	}

	/// <summary>The fold in the coordinates of a frame that has been laid out.</summary>
	public static FoldLayout Across(VisualElement frame)
	{
		if (_fold is not ({ } bounds, var separates) || frame.Width <= 0) return FoldLayout.None;
		if (frame.Handler?.PlatformView is not Android.Views.View { Width: > 0 } view) return FoldLayout.None;

		int[] origin = new int[2];
		view.GetLocationInWindow(origin);

		double scale = view.Width / frame.Width;

		return Divide(frame, new Rect((bounds.Left - origin[0]) / scale, (bounds.Top - origin[1]) / scale,
			bounds.Width() / scale, bounds.Height() / scale), separates);
	}
#elif IOS
	/// <summary>
	/// Whether the device has a hinge: it names its region flat, too. Not merely iOS 27.1, or every iPhone and iPad would be
	/// taken for a foldable, and turning one would rebuild its panes late (<see cref="PanePage.Expect"/>).
	/// </summary>
	public static bool Possible =>
		OperatingSystem.IsIOSVersionAtLeast(27, 1) && _window is not null
			&& (_hinged |= _window.GetReservedRegions(UIKit.UIViewReservedRegionKind.CreateDivision()).Length > 0);

	private static UIKit.UIWindow? _window;
	private static bool _hinged;

	/// <summary>Listens to the hinge of the device a window is shown on.</summary>
	public static void Watch(UIKit.UIWindow window)
	{
		if (!OperatingSystem.IsIOSVersionAtLeast(27, 1)) return;

		_window = window;
		window.AddInteraction(new UIKit.UIHingeInteraction((_, _) => Changed?.Invoke(null, EventArgs.Empty)));
	}

	/// <summary>The fold in the coordinates of a frame that has been laid out. iOS calls it active only while the device is partly folded.</summary>
	public static FoldLayout Across(VisualElement frame)
	{
		if (!OperatingSystem.IsIOSVersionAtLeast(27, 1)) return FoldLayout.None;
		if (frame.Handler?.PlatformView is not UIKit.UIView { Window: not null } view) return FoldLayout.None;

		foreach (UIKit.UIViewReservedRegion region in view.GetReservedRegions(UIKit.UIViewReservedRegionKind.CreateDivision()))
		{
			if (region.Active) return Divide(frame, new Rect(region.Frame.X, region.Frame.Y, region.Frame.Width, region.Frame.Height), true);
		}

		return FoldLayout.None;
	}
#else
	public static event EventHandler? Changed { add { } remove { } }

	public static bool Possible => false;

	public static FoldLayout Across(VisualElement frame) => FoldLayout.None;
#endif

#if ANDROID || IOS
	private static FoldLayout Divide(VisualElement frame, Rect fold, bool separates)
	{
		bool vertical = fold.Width < fold.Height;

		// Columns meet at a crease even on a flat display; an upper and a lower half only make sense while it stands half open.
		if (!vertical && !separates) return FoldLayout.None;

		(double offset, double gap, double whole) = vertical ? (fold.X, fold.Width, frame.Width) : (fold.Y, fold.Height, frame.Height);

		return offset >= LeastSide && whole - offset - gap >= LeastSide ? new FoldLayout(vertical, offset, gap) : FoldLayout.None;
	}
#endif
}
