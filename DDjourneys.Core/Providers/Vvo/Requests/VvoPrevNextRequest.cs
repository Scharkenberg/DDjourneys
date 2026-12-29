using System.Text.Json.Serialization;

namespace DDjourneys.Core.Providers.Vvo.Requests;

/// <summary>Earlier or later connections of a session (POST tr/prevnext): the trip request plus the session.</summary>
public sealed class VvoPrevNextRequest : VvoTripRequest
{
	[JsonPropertyName("sessionId")]
	public required string SessionId { get; init; }

	/// <summary>true: earlier connections; false: later.</summary>
	[JsonPropertyName("previous")]
	public bool Previous { get; init; }

	/// <summary>Number of earlier connections requested.</summary>
	[JsonPropertyName("numberprev")]
	public int NumberPrevious { get; init; }

	/// <summary>Number of later connections requested.</summary>
	[JsonPropertyName("numbernext")]
	public int NumberNext { get; init; }
}