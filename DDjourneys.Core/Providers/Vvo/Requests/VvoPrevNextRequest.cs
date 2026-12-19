using System.Text.Json.Serialization;

namespace DDjourneys.Core.Providers.Vvo.Requests;

/// <summary>
/// Requests earlier or later journey connections from a VVO trip-planning session: the trip request plus the session.
/// </summary>
public sealed class VvoPrevNextRequest : VvoTripRequest
{
	[JsonPropertyName("sessionId")]
	public required string SessionId { get; init; }

	/// <summary>
	/// true requests earlier connections;
	/// false requests later connections.
	/// </summary>
	[JsonPropertyName("previous")]
	public bool Previous { get; init; }

	/// <summary>
	/// Number of earlier connections requested.
	/// </summary>
	[JsonPropertyName("numberprev")]
	public int NumberPrevious { get; init; }

	/// <summary>
	/// Number of later connections requested.
	/// </summary>
	[JsonPropertyName("numbernext")]
	public int NumberNext { get; init; }
}