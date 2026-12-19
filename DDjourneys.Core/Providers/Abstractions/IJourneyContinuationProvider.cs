using DDjourneys.Core.Models;

namespace DDjourneys.Core.Providers.Abstractions;

/// <summary>
/// Optional provider capability for retrieving adjacent journeys
/// from an existing journey search context.
/// </summary>
public interface IJourneyContinuationProvider
{
	/// <summary>Earlier (<paramref name="previous"/>) or later journeys than the supplied one.</summary>
	Task<JourneyResult> GetAdjacentAsync(JourneyQuery query, Journey currentJourney, bool previous, int count,
		CancellationToken cancellationToken = default);
}