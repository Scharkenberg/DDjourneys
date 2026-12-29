using System.Globalization;
using DDjourneys.Core.Diagnostics;

namespace DDjourneys.Support;

/// <summary>
/// Every interface the app depends on with the version it speaks: the core list (<see cref="InterfaceSchemas"/>)
/// plus what only the app knows. Shown under Developer options and written at the top of the log file.
/// </summary>
public static class AppInterfaces
{
	/// <summary>The core list, the newest storage migration (kept as <c>storage.version</c>) and the lists the app stores.</summary>
	private static List<InterfaceSchema> All =>
		[
			.. InterfaceSchemas.Core,
			new("storage", InterfaceKind.Internal, AppStorage.Migrations.Max(step => step.Version).ToString(CultureInfo.InvariantCulture)),
			new("tracking-endpoints", InterfaceKind.Internal, "r2", "tracking.endpoints"),
			new("watched-lines", InterfaceKind.Internal, "r1", "watchedlines.list"),
			new("watched-line-state", InterfaceKind.Internal, "r1", "watchedlines.state"),
			new("board-cache", InterfaceKind.Internal, "r1", "boards.cache")];

	/// <summary>The build, the system and the interface list as plain text.</summary>
	public static string Report() =>
		InterfaceSchemas.Describe(
			All,
			string.Create(
				CultureInfo.InvariantCulture,
				$"DDjourneys {AppInfo.Current.VersionString} ({AppInfo.Current.BuildString}), {DeviceInfo.Platform} {DeviceInfo.VersionString}"));
}
