using DDjourneys.Core.Diagnostics;
using System.Diagnostics;

namespace DDjourneys.Support;

/// <summary>
/// Interaction latency in the log (<c>[Perf]</c> lines, only with "Log to file" on): <see cref="Tap"/> stamps the moment a
/// finger or the mouse went down, <see cref="Mark"/> writes how long after it a stage was reached (navigation asked, page
/// built, appearing, loaded, first layout). Free while logging is off.
/// </summary>
public static class Perf
{
	private static long _tap;
	private static string _what = "";

	public static void Tap(string what)
	{
		if (!DiagnosticLog.Enabled) return;

		_tap = Stopwatch.GetTimestamp();
		_what = what;
	}

	public static void Mark(string stage)
	{
		if (!DiagnosticLog.Enabled || _tap == 0) return;

		double ms = Stopwatch.GetElapsedTime(_tap).TotalMilliseconds;

		// A stage long after the last tap belongs to no interaction (a timer, a background answer).
		if (ms > 5000) return;

		DiagnosticLog.Write($"[Perf] {_what} -> {stage}: {ms:F0} ms");
	}

	/// <summary>Marks the page's appearance, then its content's first load and first layout with a size.</summary>
	public static void Follow(ContentPage page, VisualElement? body)
	{
		if (!DiagnosticLog.Enabled) return;

		string name = page.GetType().Name;

		Mark($"{name} appearing");

		if (body is null) return;

		if (!body.IsLoaded)
		{
			void Loaded(object? sender, EventArgs e)
			{
				body.Loaded -= Loaded;
				Mark($"{name} loaded");
			}

			body.Loaded += Loaded;
		}

		void Sized(object? sender, EventArgs e)
		{
			if (body.Width <= 0) return;

			body.SizeChanged -= Sized;
			Mark($"{name} laid out");
		}

		body.SizeChanged += Sized;

		// The size the page had before (returning to it) raises nothing: the next frame is the honest end then.
		body.Dispatcher.Dispatch(() => Mark($"{name} next loop pass"));
	}
}
