namespace DDjourneys.Core.Models;

/// <summary>What a passenger does between two rides.</summary>
public enum TransferKind
{
	Unknown,

	/// <summary>Same platform or immediate interchange.</summary>
	SameStop,

	/// <summary>Requires platform/track change.</summary>
	PlatformChange,

	/// <summary>Waiting for a connecting service at the same location.</summary>
	Waiting,

	/// <summary>Walk between locations, platforms, stops, or stations.</summary>
	Walk,

	/// <summary>Stairs, a lift, a ramp.</summary>
	Accessibility
}