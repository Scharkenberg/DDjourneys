using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using DDjourneys.Core.Diagnostics;
using DDjourneys.Core.Tracking;
using DDjourneys.Core.Tracking.Live;
using DDjourneys.Localization;
using Foundation;
using ObjCRuntime;

namespace DDjourneys.Platforms.iOS.LiveJourney;

internal enum LiveActivityState
{
	/// <summary>Not possible now: switched off, the app is not in front, or a build without the Swift part.</summary>
	Unavailable = 0,
	Shown = 1,

	/// <summary>The user swiped this journey's Live Activity away.</summary>
	Dismissed = 2
}

/// <summary>
/// The Live Activity (Lock Screen, Dynamic Island). ActivityKit speaks Swift only: <c>DDLive.framework</c>
/// (<c>Platforms/iOS/LiveActivity</c>, built and embedded by <c>_ios.yml</c>) is loaded on first use.
/// </summary>
internal static partial class LiveActivityBridge
{
	private static readonly Lazy<IntPtr> Bridge = new(Load);

	private static IntPtr Load()
	{
		string path = Path.Combine(NSBundle.MainBundle.BundlePath, "Frameworks", "DDLive.framework", "DDLive");

		if (Dlfcn.dlopen(path, Dlfcn.Mode.Now) == IntPtr.Zero)
		{
			DiagnosticLog.Write($"[Live Activity] not in this build: {Dlfcn.dlerror()}");

			return IntPtr.Zero;
		}

		return Class.GetHandle("DDLiveBridge");
	}

	public static LiveActivityState Show(LiveJourneyContent content)
	{
		// The bar runs over the whole journey: where it stood, and when it stood there.
		DateTimeOffset? start =
			content.Segments.Count > 0 ? (content.PositionAt ?? DateTimeOffset.UtcNow) - TimeSpan.FromSeconds(content.Position) : null;
		DateTimeOffset? end = start + TimeSpan.FromSeconds(content.Segments.Sum());

		var state =
			new JsonObject
			{
				["plan"] = content.PlanId,
				["title"] = content.Title,
				["text"] = content.Text,
				["detail"] = string.IsNullOrEmpty(content.SubText) ? null : content.SubText,
				["short"] = string.IsNullOrEmpty(content.ShortText) ? null : content.ShortText,
				["phase"] =
					content.Phase switch
					{
						TrackingPhase.AtRisk => "risk",
						TrackingPhase.Cancelled => "cancelled",
						TrackingPhase.AtInterchange => "walk",
						TrackingPhase.InProgress => "ride",
						_ => "wait"
					},
				["asOf"] =
					string.Format(CultureInfo.CurrentCulture, LocalizationService.Current.CurrentStrings.Tracking.AsOf, Support.Format.Time(Support.Format.Now())),
				["next"] = content.When?.ToUnixTimeSeconds(),
				["start"] = start?.ToUnixTimeSeconds(),
				["end"] = end?.ToUnixTimeSeconds()
			};

		var result = (LiveActivityState)(int)Call("show:", state.ToJsonString());

		DiagnosticLog.Write($"[Live Activity] {content.Phase}: {result}");

		return result;
	}

	public static void End() => Call("end:", string.Empty);

	/// <summary>Ends what an earlier run of the app left behind and is over.</summary>
	public static void Sweep() => Call("sweep:", string.Empty);

	private static nint Call(string selector, string argument)
	{
		if (Bridge.Value == IntPtr.Zero) return 0;

		using var text = new NSString(argument);

		return Send(Bridge.Value, Selector.GetHandle(selector), text.Handle);
	}

	[LibraryImport("/usr/lib/libobjc.dylib", EntryPoint = "objc_msgSend")]
	private static partial nint Send(IntPtr receiver, IntPtr selector, IntPtr argument);
}
