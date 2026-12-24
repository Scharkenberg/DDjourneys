namespace DDjourneys.Core.Models;

/// <summary>A connection the user named and kept: where from, which stopovers, where to.</summary>
public sealed record SavedRoute(string Name, Location From, Location To, IReadOnlyList<Stopover> Stopovers)
{
	/// <summary>"From → Stopover → To", for lists.</summary>
	public string Description => string.Join(" → ", (string[])[From.Name, .. Stopovers.Select(stop => stop.Place.Name), To.Name]);
}
