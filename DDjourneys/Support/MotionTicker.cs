using Microsoft.Maui.Animations;

namespace DDjourneys.Support;

/// <summary>
/// The clock of all MAUI animations. MAUI asks it before every animation whether the system allows them and jumps to the
/// end where not (a running one with its next tick); here the app's own switch (<see cref="Motion.Enabled"/>) answers too.
/// </summary>
#if ANDROID
internal sealed class MotionTicker(Microsoft.Maui.Platform.IEnergySaverListenerManager saver) : PlatformTicker(saver)
#else
internal sealed partial class MotionTicker : PlatformTicker
#endif
{
	public override bool SystemEnabled => base.SystemEnabled && Motion.Enabled;
}
