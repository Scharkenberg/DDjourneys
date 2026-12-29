using System.Text.Json.Serialization;

namespace DDjourneys.Core.Providers.Vvo.Models;

/// <summary>Any answer of the VVO WebAPI: it says in the body whether the request worked.</summary>
public interface IVvoAnswer
{
	VvoStatus? Status { get; }
}

public sealed class VvoPointResponse : IVvoAnswer
{
	public VvoStatus? Status { get; init; }

	/// <summary>The entries as pipe-delimited strings.</summary>
	[JsonPropertyName("Points")]
	public IReadOnlyList<string> RawPoints { get; init; } = [];

	/// <summary>The entries read; done anew on every access.</summary>
	[JsonIgnore]
	public IReadOnlyList<VvoPoint> Points => [.. RawPoints.Select(VvoPoint.Parse)];
}

public sealed class VvoStatus
{
	/// <summary>"Ok", "NoData", "ServerError", ...</summary>
	public string? Code { get; init; }

	public string? Message { get; init; }
}
