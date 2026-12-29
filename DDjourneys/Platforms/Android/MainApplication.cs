using Android.App;
using Android.Runtime;
using DDjourneys.Platforms.Android.Disruptions;

namespace DDjourneys.Platforms.Android;

[Application]
public class MainApplication(IntPtr handle, JniHandleOwnership ownership) : MauiApplication(handle, ownership)
{
	protected override MauiApp CreateMauiApp() => MauiProgram.CreateMauiApp();

	public override void OnCreate()
	{
		base.OnCreate();

		WatchedLinesScheduling.Attach();
	}
}
