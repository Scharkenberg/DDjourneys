using System.Globalization;
using DDjourneys.Core.Models;
using DDjourneys.Core.Tracking.Live;

namespace DDjourneys.Core.Services;

/// <summary>
/// One vehicle shown where its times say it should be. Its way may be another run's of the same pattern, or its own as it
/// was last asked for: the shift says how much later it is by now.
/// </summary>
public sealed class EstimatedRun(string key, string line, RunTrack track)
{
	/// <summary>A correction smaller than this is no reason to drive backwards: the vehicle waits until the time has caught up.</summary>
	private const double MaxStepBack = 400;

	// Written by a pass in the background, read by the page: the way and its shift are always changed together.
	// Row: the way is another run's by the timetable, and this row of a board places it.
	private sealed record Timing(RunTrack Way, TimeSpan Shift, Departure? Row = null);

	private volatile Timing _timing = new(track, TimeSpan.Zero);

	private double? _meters;

	public string Key { get; } = key;

	public string Line { get; } = line;

	public string? Direction { get; init; }

	/// <summary>The run as it can be asked for, by the times of its last board.</summary>
	public Departure? Departure { get; set; }

	/// <summary>When the vehicle is at its last stop.</summary>
	public DateTimeOffset End
	{
		get
		{
			Timing timing = _timing;

			return timing.Way.End + timing.Shift;
		}
	}

	/// <summary>When the run arrives by the times it was last asked for, no shift added.</summary>
	public DateTimeOffset Arrives => _timing.Way.Stops[^1].Time ?? _timing.Way.End;

	/// <summary>The run by its own times.</summary>
	public void Follow(RunTrack way, TimeSpan shift) => _timing = new Timing(way, shift);

	/// <summary>The same way, later or earlier than it was asked for.</summary>
	public void Follow(TimeSpan shift) => _timing = _timing with { Shift = shift };

	/// <summary>The way of another run by the timetable, moved to when a board says this one is at the stop with the index.</summary>
	public void Follow(RunTrack plan, int stop, Departure row) => _timing = new Timing(plan, row.Effective - plan.Stops[stop].Time!.Value, row);

	/// <summary>The vehicle at the moment; null before the run starts and after it has ended. For one reader: it remembers how far the vehicle was.</summary>
	public LiveVehicle? At(DateTimeOffset now)
	{
		Timing timing = _timing;

		if (timing.Way.Place(now - timing.Shift) is not { } place) return null;

		if (_meters is { } before && place.Meters < before && before - place.Meters < MaxStepBack)
		{
			(double latitude, double longitude) = timing.Way.PointAt(before);

			place = place with { Latitude = latitude, Longitude = longitude, Meters = before };
		}

		_meters = place.Meters;

		CoursePoint next = timing.Way.Stops[place.Next];

		return new LiveVehicle
		{
			Key = Key,
			Line = int.TryParse(Line, NumberStyles.None, CultureInfo.InvariantCulture, out int number) ? number : 0,
			Name = Line,
			Direction = Direction,
			NextStop = next.Name,
			Latitude = place.Latitude,
			Longitude = place.Longitude,
			Time = now,
			Delay = timing.Row is { } row ? row.Delay : next.Time + timing.Shift - next.Scheduled,
			Source = VehicleSource.Estimated,
			Departure = Departure
		};
	}

	/// <summary>How much later than estimated a vehicle was where it reported itself; null when it is not this run.</summary>
	private TimeSpan? OffsetOf(LiveVehicle vehicle)
	{
		Timing timing = _timing;

		return timing.Way.OffsetOf(vehicle.Latitude, vehicle.Longitude, vehicle.Time - timing.Shift);
	}

	/// <summary>
	/// The estimates that no vehicle has reported itself for: each fresh position takes away the one run of its line
	/// that explains it best.
	/// </summary>
	public static IReadOnlyList<LiveVehicle> Unreported(IReadOnlyList<EstimatedRun> runs, IEnumerable<LiveVehicle> reported, DateTimeOffset now)
	{
		List<EstimatedRun> open = [.. runs];

		foreach (LiveVehicle vehicle in reported)
		{
			if (vehicle.IsEstimated || !PositionSnapping.IsFresh(vehicle.Time, now)) continue;

			EstimatedRun? best = null;
			TimeSpan least = TimeSpan.MaxValue;

			foreach (EstimatedRun run in open)
			{
				if (run.Line == vehicle.Name && run.OffsetOf(vehicle)?.Duration() is { } offset && offset < least)
				{
					best = run;
					least = offset;
				}
			}

			if (best is not null) open.Remove(best);
		}

		return [.. open.Select(run => run.At(now)).OfType<LiveVehicle>()];
	}
}
