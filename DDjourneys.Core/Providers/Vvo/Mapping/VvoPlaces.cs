using DDjourneys.Core.Models;

namespace DDjourneys.Core.Providers.Vvo.Mapping;

/// <summary>
/// A VVO quirk: places in Dresden often come without a city, as if Dresden were the default. Everywhere the app
/// shows a place it shows the city, so the implicit one is made explicit when the provider's data is mapped.
/// </summary>
public static class VvoPlaces
{
	public const string ImplicitCity = "Dresden";

	/// <summary>The city of a stop, an address or a place of interest: as sent, else Dresden.</summary>
	public static string Resolve(string? place) =>
		string.IsNullOrWhiteSpace(place) ? ImplicitCity : place.Trim();

	/// <summary>
	/// Same, for a searched location. A bare coordinate has no city of its own (it may lie anywhere), so it
	/// keeps whatever the provider said.
	/// </summary>
	public static string? Resolve(string? place, PlaceKind kind) =>
		kind == PlaceKind.Coordinate ? place : Resolve(place);

	/// <summary>A few stops of a trip answer say "DD" for Dresden ("DD Laubegast Kronstädter Platz").</summary>
	public static string RunStopName(string? name) =>
		name?.Trim() is not { } text ? string.Empty : text.StartsWith("DD ", StringComparison.Ordinal) ? $"{ImplicitCity} {text[3..].TrimStart()}" : text;

	/// <summary>
	/// The city of a stop in a trip answer, which names none. Dresden only where the name itself says so (regional
	/// trains: "Dresden Bahnhof Mitte"); anything else would be a guess (line 219 runs in Pirna).
	/// </summary>
	public static string? OfRunStop(string? place, string? name) =>
		!string.IsNullOrWhiteSpace(place) ? place.Trim()
		: name?.TrimStart().StartsWith(ImplicitCity + " ", StringComparison.OrdinalIgnoreCase) == true ? ImplicitCity
		: null;
}
