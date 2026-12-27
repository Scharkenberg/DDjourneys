using Foundation;

namespace DDjourneys.Platforms.iOS;

[Register("AppDelegate")]
public class AppDelegate : MauiUIApplicationDelegate
{
	protected override MauiApp CreateMauiApp() => MauiProgram.CreateMauiApp();
}

/// <summary>Named in Info.plist: the app's one window lives in a scene (iOS 27 starts nothing without one).</summary>
[Register("SceneDelegate")]
public class SceneDelegate : MauiUISceneDelegate;
