using DDjourneys.Core.Providers.Abstractions;

namespace DDjourneys.Core.Providers.Vvo;

/// <summary>Description of the VVO provider (Verkehrsverbund Oberelbe, Dresden).</summary>
public static class VvoProviderInfo
{
	public const string Id = "vvo";

	/// <summary>
	/// Stops whose lines together are nearly all of the city's, the ones that name the most first: where to look for a line
	/// of which only the name is known (asked one after the other until one names it; counted 2026-12-28).
	/// </summary>
	public static IReadOnlyList<(string Id, string Name)> Hubs { get; } =
	[
		("33000028", "Hauptbahnhof"), ("33000037", "Postplatz"), ("33000052", "Schillerplatz"), ("33000791", "Prohlis Gleisschleife"),
		("33000658", "Bahnhof Klotzsche"), ("33000016", "Bahnhof Neustadt"), ("33000115", "Wasaplatz"), ("33000205", "Mickten"), ("33000144", "Tharandter Straße"),
		("33000935", "Lockwitz"), ("33000191", "Bahnhof Mitte"), ("33000761", "Tolkewitz Schulcampus"), ("33003002", "Leonardo-da-Vinci-Straße"),
		("33000617", "Flughafen")
	];

	public static ProviderInfo Value { get; } =
		new(
			Id,
			"VVO",
			"Verkehrsverbund Oberelbe",
			"Sachsen",
			"Dresden · Meißen · Pirna · Bautzen · Görlitz",
			ProviderCapabilities.Journeys
			| ProviderCapabilities.Places
			| ProviderCapabilities.Continuation
			| ProviderCapabilities.Tracking
			| ProviderCapabilities.Occupancy
			| ProviderCapabilities.Platforms
			| ProviderCapabilities.RoutingPreferences
			| ProviderCapabilities.Departures
			| ProviderCapabilities.Disruptions
			| ProviderCapabilities.NetworkInfo
			| ProviderCapabilities.JourneyExtras
			| ProviderCapabilities.LiveVehicles
			| ProviderCapabilities.Fares
			| ProviderCapabilities.WalkToStops
			| ProviderCapabilities.SupplementFilter
			| ProviderCapabilities.OpenData,
			Center: new MapCenter("Dresden", 51.0504, 13.7373));
}
