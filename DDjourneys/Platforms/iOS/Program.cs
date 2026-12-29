using UIKit;

namespace DDjourneys.Platforms.iOS;

public static class Program
{
	private static void Main(string[] args)
	{
		Support.CrashNote.Watch();

		// Names could not be looked up through plain sockets in the Native AOT builds, while the web view and the widget got
		// through. Every answer is asked for anew (the app keeps what may be kept), and no site of a notice leaves a cookie.
		Core.Api.ApiClient.SystemHandler = () => new System.Net.Http.NSUrlSessionHandler { DisableCaching = true, UseCookies = false };

		Support.Perf.Start("main");
		UIApplication.Main(args, null, typeof(AppDelegate));
	}
}
