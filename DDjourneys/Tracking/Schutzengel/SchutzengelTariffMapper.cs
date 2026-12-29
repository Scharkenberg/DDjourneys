using System.Globalization;
using System.Text.RegularExpressions;

namespace DDjourneys.Tracking.Schutzengel;

/// <summary>Price and fare-zone fields of the raw data.</summary>
internal static partial class SchutzengelTariffMapper
{
	internal static int ParsePrice(string? price)
	{
		if (string.IsNullOrWhiteSpace(price)) return 0;

		return int.TryParse(price.Replace(",", string.Empty, StringComparison.Ordinal), NumberStyles.Integer,
			CultureInfo.InvariantCulture, out int value) ? value : 0;
	}

	/// <summary>The first two zones, empty where there is none.</summary>
	internal static string[] ZoneStrings(string? value)
	{
		string[] parts = (value ?? string.Empty).Split(',');

		string At(int index) => index < parts.Length ? ZoneNoiseRx().Replace(parts[index], string.Empty).Trim() : string.Empty;

		return [At(0), At(1)];
	}

	[GeneratedRegex(@"TZ\s|\(\d+\)")]
	private static partial Regex ZoneNoiseRx();
}
