using DDjourneys.Core.Diagnostics;

namespace DDjourneys.Support;

/// <summary>
/// The text of what ended the app, in <c>crash.txt</c> beside the log, whether the log is on or not: a crash at the start
/// leaves no other trace of its cause.
/// </summary>
public static class CrashNote
{
	private static bool _written;

	/// <summary>Called before anything can fail.</summary>
	public static void Watch()
	{
		AppDomain.CurrentDomain.UnhandledException += (_, e) => Keep($"Unhandled exception (terminating={e.IsTerminating})", e.ExceptionObject);
#if IOS
		// An exception on its way through UIKit ends the app there.
		ObjCRuntime.Runtime.MarshalManagedException += (_, e) => Keep("Exception on its way into UIKit", e.Exception);
#endif
	}

	private static void Keep(string what, object? error)
	{
		DiagnosticLog.Write($"{what}: {error}");

		try
		{
			string path = Path.Combine(FileSystem.AppDataDirectory, "crash.txt");
			string text = $"{DateTimeOffset.Now:u} {AppInfo.Current.VersionString} ({AppInfo.Current.BuildString}) {what}\n{error}\n\n";

			// The first one of a run is the cause, the others follow from it.
			if (_written) File.AppendAllText(path, text);
			else File.WriteAllText(path, text);

			_written = true;
		}
		catch (Exception) { }
	}
}
