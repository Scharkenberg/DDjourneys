using UIKit;

namespace DDjourneys.Platforms.iOS;

public static class Program
{
	private static void Main(string[] args)
	{
		Support.CrashNote.Watch();
		Support.Perf.Start("main");
		UIApplication.Main(args, null, typeof(AppDelegate));
	}
}
