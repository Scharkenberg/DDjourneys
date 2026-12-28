using Android.App;
using Android.Runtime;
using AndroidX.Window.Java.Layout;
using AndroidX.Window.Layout;
using DDjourneys.Support;

namespace DDjourneys.Platforms.Android;

/// <summary>Reports the fold of the display to <see cref="Folds"/> while the window is on screen (Jetpack WindowManager).</summary>
internal sealed class FoldWatcher(Activity activity) : Java.Lang.Object, AndroidX.Core.Util.IConsumer, Java.Util.Concurrent.IExecutor
{
	private readonly WindowInfoTrackerCallbackAdapter _tracker = new(WindowInfoTracker.Companion.GetOrCreate(activity));

	/// <summary>The hinge sensor, which a foldable declares: nothing is loaded for a fold on any other device.</summary>
	public static bool CanFold { get; } =
		global::Android.App.Application.Context.PackageManager?.HasSystemFeature("android.hardware.sensor.hinge_angle") == true;

	public void Start(Activity activity) => _tracker.AddWindowLayoutInfoListener(activity, this, this);

	public void Stop() => _tracker.RemoveWindowLayoutInfoListener(this);

	public void Execute(Java.Lang.IRunnable? command) => MainThread.BeginInvokeOnMainThread(() => command?.Run());

	public void Accept(Java.Lang.Object? value)
	{
		if (value is not WindowLayoutInfo layout) return;

		(global::Android.Graphics.Rect Bounds, bool Separates)? found = null;

		foreach (IDisplayFeature feature in layout.DisplayFeatures)
		{
			if (feature.JavaCast<IFoldingFeature>() is not { } fold) continue;

			// Of the two folds of a tri-fold the one that is bent counts.
			if (found is null || fold.IsSeparating) found = (fold.Bounds, fold.IsSeparating);
		}

		Folds.Report(found);
	}
}
