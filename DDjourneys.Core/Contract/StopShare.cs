using DDjourneys.Core.Models;

namespace DDjourneys.Core.Contract;

/// <summary>
/// What a shared stop is made of: its label, the app's own link to its board, and the geo link every phone understands.
/// </summary>
/// <param name="Name">The display label: "Postplatz, Dresden" (<see cref="StopLabel.Compose(string?, string?)"/>).</param>
/// <param name="AppLink">The board link of the stop, as <see cref="ContractLinks.Departures"/> builds it.</param>
/// <param name="GeoLink">A <c>geo:lat,lon?q=name</c> link (the interchange form of docs/EXTERNAL_CONTRACT.md §8), or null when the stop has no coordinates.</param>
public sealed record StopSharePayload(string Name, Uri AppLink, string? GeoLink)
{
	/// <summary>What the QR code carries: a camera app opens a map at the stop with it. Null without coordinates.</summary>
	public string? QrPayload => GeoLink;
}

public static class StopShare
{
	public static StopSharePayload For(Location stop)
	{
		string label = StopLabel.Compose(stop);
		string name = StopLabel.NameFor(stop.Name, stop.Place);

		// The name without the city goes along (docs/EXTERNAL_CONTRACT.md §8): the receiving app searches it when it
		// uses another provider than the one the key names.
		var linkPlace = stop.StopKey is { } key
			? new ContractPlace(OrNull(name), key, null, null)
			: new ContractPlace(OrNull(name), null, stop.Latitude, stop.Longitude);

		return new StopSharePayload(label, ContractLinks.Departures(linkPlace), GeoLink(stop));
	}

	/// <summary>
	/// A <c>geo:lat,lon?q=name</c> link in the shape of docs/EXTERNAL_CONTRACT.md §8, the name without the city; null
	/// without coordinates.
	/// </summary>
	public static string? GeoLink(Location stop)
	{
		if (stop is not { Latitude: { } latitude, Longitude: { } longitude }) return null;

		string name = StopLabel.NameFor(stop.Name, stop.Place);
		string position = FormattableString.Invariant($"{latitude:0.######},{longitude:0.######}");

		return string.IsNullOrWhiteSpace(name)
			? $"geo:{position}"
			: $"geo:{position}?q={Uri.EscapeDataString(name)}";
	}

	private static string? OrNull(string value) => string.IsNullOrWhiteSpace(value) ? null : value;
}
