using DDjourneys.Core.Services;

namespace DDjourneys.Core.Models;

/// <summary>One stop of a run, and the time the run reaches it when the schedule carries one.</summary>
public readonly record struct CourseStop(string Name, DateTimeOffset? At);

/// <summary>
/// A journey plans a transfer at a stop, but the run the passenger is riding also serves the destination later on. Stops
/// are matched by their whole name; spaces and case do not matter.
/// </summary>
public static class StayInVehicle
{
	/// <summary>When the run reaches the destination, when its schedule says.</summary>
	public sealed record Hint(DateTimeOffset? At);

	/// <summary>
	/// The run also serves the destination after the transfer stop, or null when it does not (also when the
	/// transfer stop is not in the run's list at all).
	/// </summary>
	/// <param name="run">The run's stops in travel order (the vehicle's course, which may reach past the transfer stop).</param>
	public static Hint? After(IReadOnlyList<CourseStop> run, string transferName, string destinationName)
	{
		if (string.IsNullOrWhiteSpace(transferName) || string.IsNullOrWhiteSpace(destinationName)) return null;

		foreach (CourseStop stop in run.SkipWhile(stop => !LineCourseService.SameLine(stop.Name, transferName)).Skip(1))
		{
			if (LineCourseService.SameLine(stop.Name, destinationName)) return new Hint(stop.At);
		}

		return null;
	}
}
