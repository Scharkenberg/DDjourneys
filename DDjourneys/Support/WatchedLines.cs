using DDjourneys.Core.Diagnostics;
using DDjourneys.Core.Models;
using DDjourneys.Core.Services;
using DDjourneys.Core.Storage;

namespace DDjourneys.Support;

/// <summary>
/// The watched lines on the device (key <c>watchedlines.list</c>, the pure list is <see cref="WatchedLineList"/>)
/// and the check that makes them real: fetch the route changes of the selected provider, report the watched
/// lines' active disruptions, compare each line's fingerprint with the last stored one (key
/// <c>watchedlines.state</c>, <see cref="WatchedLineStateList"/>) and answer what changed. The state entries
/// of other providers stay; the checked provider's are replaced wholesale. The first check of a line is a
/// baseline, never a change — the passenger saw the current state when they watched the line.
/// </summary>
public static class WatchedLines
{
	private const string ListKey = "watchedlines.list";
	private const string StateKey = "watchedlines.state";

	/// <summary>One check of the union at a time: the tracker loop, the background worker and a page refresh
	/// may land together, and a second answer would only race the first.</summary>
	private static readonly SemaphoreSlim CheckGate = new(1, 1);

	/// <summary>
	/// Raised after the list changed (every successful toggle). The platform layer re-reads <see cref="Load"/>
	/// then and keeps its periodic background work in step (scheduled while the list has
	/// lines, cancelled when it is empty); nothing platform-specific lives here.
	/// </summary>
	public static event EventHandler? Changed;

	/// <summary>All watched lines, of every provider.</summary>
	private static IReadOnlyList<WatchedLine>? _list;

	public static IReadOnlyList<WatchedLine> Load()
	{
		try
		{
			// Kept until the next toggle (the one writer): a list of line rows asks once per row.
			return _list ??= WatchedLineList.Parse(Preferences.Default.Get(ListKey, string.Empty));
		}
		catch (Exception ex)
		{
			DiagnosticLog.Write($"Reading the watched lines failed: {ex.Message}");

			return [];
		}
	}

	public static bool IsWatched(string providerId, string? lineName) =>
		WatchedLineList.Contains(Load(), providerId, lineName);

	/// <summary>
	/// Watches or forgets the line of one provider (the same-line rule applies). The periodic background check
	/// (Android) follows through <see cref="Changed"/>.
	/// </summary>
	/// <returns>Whether the line is watched now.</returns>
	public static bool Toggle(string providerId, string lineName)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(providerId);
		ArgumentException.ThrowIfNullOrWhiteSpace(lineName);

		bool watched = !IsWatched(providerId, lineName);

		try
		{
			Preferences.Default.Set(ListKey,
				WatchedLineList.Write(WatchedLineList.With(Load(), providerId, lineName, watched)));
			_list = null;
		}
		catch (Exception ex)
		{
			DiagnosticLog.Write($"Remembering the watched lines failed: {ex.Message}");

			return !watched;
		}

		Changed?.Invoke(null, EventArgs.Empty);

		return watched;
	}

	/// <summary>
	/// Checks the stored watched lines of <paramref name="providerId"/> against the provider's current route
	/// changes and remembers their state. Answers the lines that have an active disruption and the lines whose
	/// state changed since the last check (<see cref="LineDisruptionChangeKind.FirstSeen"/> for a baseline).
	/// Nothing is fetched for an empty watch set, and a check that finds another one running answers empty.
	/// Failures propagate (callers keep what they show). The ride lines of a followed journey are NOT part of
	/// this: they have their own check and their own, unstored state (<see cref="CheckTrackedAsync"/>), so
	/// neither check can use up the other's news. <paramref name="tells"/>: the caller tells the passenger what changed;
	/// without it a changed line keeps its old state, so the background check still finds the news.
	/// </summary>
	public static async Task<WatchedLineCheckResult> CheckAsync(NetworkService network, string providerId, bool tells,
		CancellationToken cancellationToken = default)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(providerId);

		IReadOnlyList<string> watchSet = LineDisruptions.WatchSet(Load(), providerId, []);

		if (watchSet.Count == 0 || !await CheckGate.WaitAsync(0, cancellationToken).ConfigureAwait(false))
		{
			return new WatchedLineCheckResult([], []);
		}

		try
		{
			DisruptionReport report =
				await network.GetDisruptionsAsync(false, cancellationToken).ConfigureAwait(false);

			return Evaluate(providerId, watchSet, report, DateTimeOffset.UtcNow, tells);
		}
		finally
		{
			CheckGate.Release();
		}
	}

	// The state of the ride lines of followed journeys: kept for the life of the process only (the auto-watch
	// is ephemeral by design) and apart from the stored lines' state.
	private static readonly List<WatchedLineState> TrackedStates = [];
	private static readonly Lock TrackedGate = new();

	/// <summary>
	/// The auto-watch of a journey under way: the lines of <paramref name="rideLines"/> whose disruptions CHANGED
	/// since the last tracked check (the first sight of a line is its baseline, never news). The stored watched
	/// lines and their state are left alone - their news belongs to <see cref="CheckAsync"/> and its callers.
	/// Null when no check ran (nothing to check, or another check holds the gate).
	/// </summary>
	public static async Task<IReadOnlyList<LineDisruptionChange>?> CheckTrackedAsync(NetworkService network,
		string providerId, IReadOnlyList<string> rideLines, CancellationToken cancellationToken = default)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(providerId);

		IReadOnlyList<string> watchSet = LineDisruptions.WatchSet([], providerId, rideLines);

		if (watchSet.Count == 0 || !await CheckGate.WaitAsync(0, cancellationToken).ConfigureAwait(false))
		{
			return null;
		}

		DisruptionReport report;

		try
		{
			report = await network.GetDisruptionsAsync(false, cancellationToken).ConfigureAwait(false);
		}
		finally
		{
			CheckGate.Release();
		}

		IReadOnlyList<LineDisruptionReport> lines =
			LineDisruptions.Report(watchSet, report.Changes, DateTimeOffset.UtcNow);

		IReadOnlyList<LineDisruptionChange> changes;

		lock (TrackedGate)
		{
			changes = LineDisruptions.Diff((WatchedLineState[])[.. TrackedStates], providerId, lines);

			// Lines of rides that are over keep their state: a journey followed again later in the same
			// process is compared with what was last seen, not treated as new.
			foreach (LineDisruptionReport line in lines)
			{
				string key = BoardFilter.LineKey(line.LineName);

				TrackedStates.RemoveAll(
					state => string.Equals(state.ProviderId, providerId, StringComparison.OrdinalIgnoreCase)
						&& string.Equals(state.Line, key, StringComparison.Ordinal));

				TrackedStates.Add(new WatchedLineState(providerId, key, line.Fingerprint));
			}
		}

		// The answer is as good for the session view as any other.
		WatchedLineStatus.Adopt(providerId, report);

		return (List<LineDisruptionChange>)[.. changes.Where(change => change.Kind == LineDisruptionChangeKind.Changed)];
	}

	private static WatchedLineCheckResult Evaluate(string providerId, IReadOnlyList<string> watchSet,
		DisruptionReport report, DateTimeOffset now, bool tells)
	{
		IReadOnlyList<LineDisruptionReport> lines = LineDisruptions.Report(watchSet, report.Changes, now);

		IReadOnlyList<WatchedLineState> previous = ReadState();
		IReadOnlyList<LineDisruptionChange> changed = LineDisruptions.Diff(previous, providerId, lines);
		HashSet<string> untold =
			tells ? [] : [.. changed.Where(change => change.Kind == LineDisruptionChangeKind.Changed).Select(change => BoardFilter.LineKey(change.LineName))];

		// The provider's own states are replaced wholesale (unwatched lines' states go); other providers' stay.
		List<WatchedLineState> states =
			[.. previous.Where(state => !string.Equals(state.ProviderId, providerId, StringComparison.OrdinalIgnoreCase))];

		foreach (LineDisruptionReport line in lines)
		{
			string key = BoardFilter.LineKey(line.LineName);
			WatchedLineState? kept = untold.Contains(key)
				? previous.FirstOrDefault(state => state.Line == key && string.Equals(state.ProviderId, providerId, StringComparison.OrdinalIgnoreCase))
				: null;

			states.Add(kept ?? new WatchedLineState(providerId, key, line.Fingerprint));
		}

		try
		{
			Preferences.Default.Set(StateKey, WatchedLineStateList.Write(states));
		}
		catch (Exception ex)
		{
			DiagnosticLog.Write($"Remembering the disruption state of the watched lines failed: {ex.Message}");
		}

		WatchedLineStatus.Adopt(providerId, report);

		return new WatchedLineCheckResult(
			(List<LineDisruptionReport>)[.. lines.Where(line => line.HasActive)],
			changed);
	}

	private static IReadOnlyList<WatchedLineState> ReadState()
	{
		try
		{
			return WatchedLineStateList.Parse(Preferences.Default.Get(StateKey, string.Empty));
		}
		catch (Exception ex)
		{
			DiagnosticLog.Write($"Reading the disruption state of the watched lines failed: {ex.Message}");

			return [];
		}
	}
}
