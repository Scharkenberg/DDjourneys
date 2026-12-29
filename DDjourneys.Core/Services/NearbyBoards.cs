using DDjourneys.Core.Diagnostics;
using DDjourneys.Core.Models;

namespace DDjourneys.Core.Services;

/// <summary>
/// The next departures of one stop, or of several stops around a position, for the nearby widget and the departures
/// page's nearby rows. A stop that fails answers empty instead of failing the whole pass.
/// </summary>
public static class NearbyBoards
{
	/// <summary>Rows kept beyond what is shown: departures that have left by the time the widget is drawn again.</summary>
	public const int Spare = 2;

	/// <summary>Stops asked at the same time.</summary>
	public const int AtATime = 3;

	/// <summary>How long after its time a departure still counts as "next" in a nearby row's preview.</summary>
	private static readonly TimeSpan GoneAfter = TimeSpan.FromMinutes(1);

	/// <summary>
	/// The next <paramref name="keep"/> departures of one stop; more are asked for when a line filter keeps only some.
	/// </summary>
	public static async Task<IReadOnlyList<Departure>> NextOfAsync(DepartureService departures, Location stop,
		bool arrival, int keep, IReadOnlyList<string>? lines, ModeFilter modes, int timeoutSeconds,
		CancellationToken cancellationToken = default)
	{
		DepartureBoard board =
			await departures
				.GetDeparturesAsync(
					new DepartureQuery
					{
						Stop = stop,
						IsArrival = arrival,
						Limit = keep * (lines is { Count: > 0 } ? 3 : 1),
						Modes = modes,
						TimeoutSeconds = timeoutSeconds
					},
					cancellationToken).ConfigureAwait(false);

		return Keep(board.Departures, keep, lines);
	}

	/// <summary>The line filter (when one is set) and the cut.</summary>
	public static IReadOnlyList<Departure> Keep(IReadOnlyList<Departure> board, int keep,
		IReadOnlyList<string>? lines)
	{
		return [.. BoardFilter.Apply(board, lines, showCancelled: true).Take(keep)];
	}

	/// <summary>
	/// One board per stop, in the order the stops were given, <see cref="AtATime"/> at a time.
	/// </summary>
	public static async Task<IReadOnlyList<Departure>[]> LoadAsync(DepartureService departures,
		IReadOnlyList<Location> stops, bool arrival, int keep, IReadOnlyList<string>? lines, ModeFilter modes,
		int timeoutSeconds, CancellationToken cancellationToken = default)
	{
		var boards = new IReadOnlyList<Departure>[stops.Count];

		if (stops.Count == 0) return boards;

		using var gate = new SemaphoreSlim(AtATime);

		await Task.WhenAll(
			stops.Select(
				async (stop, index) =>
				{
					await gate.WaitAsync(cancellationToken).ConfigureAwait(false);

					try
					{
						boards[index] =
							await NextOfAsync(departures, stop, arrival, keep, lines, modes, timeoutSeconds, cancellationToken)
								.ConfigureAwait(false);
					}
					catch (Exception ex) when (ex is not OperationCanceledException)
					{
						DiagnosticLog.Write($"[Boards] departures of {stop.Name} failed: {ex.Message}");

						boards[index] = [];
					}
					finally
					{
						gate.Release();
					}
				})).ConfigureAwait(false);

		return boards;
	}

	/// <summary>
	/// What a nearby row previews: the next <paramref name="count"/> departures that really leave (not
	/// cancelled, not already gone), in the order the board gave them.
	/// </summary>
	public static IReadOnlyList<Departure> Previews(IReadOnlyList<Departure> board, int count,
		DateTimeOffset now)
	{
		return
			[.. board.Where(departure => !departure.IsCancelled && now - departure.Effective < GoneAfter)
				.Take(Math.Max(0, count))];
	}
}
