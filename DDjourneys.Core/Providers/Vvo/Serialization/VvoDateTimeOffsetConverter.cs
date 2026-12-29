using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using DDjourneys.Core.Diagnostics;

namespace DDjourneys.Core.Providers.Vvo.Serialization;

/// <summary>
/// Converts Microsoft JSON dates used by the VVO WebAPI
/// into DateTimeOffset values. One that cannot be read is left out: it must not cost the whole answer.
///
/// Example:
/// /Date(1512770460000+0100)/
/// </summary>
public sealed class VvoDateTimeOffsetConverter
	: JsonConverter<DateTimeOffset?>
{
	private const string Prefix = "/Date(";

	public override DateTimeOffset? Read(ref Utf8JsonReader reader, Type typeToConvert,
		JsonSerializerOptions options)
	{
		if (reader.TokenType == JsonTokenType.Null) return null;

		if (reader.TokenType != JsonTokenType.String)
		{
			reader.Skip();

			return null;
		}

		string? value = reader.GetString();

		if (string.IsNullOrWhiteSpace(value)) return null;

		if (!value.StartsWith(Prefix, StringComparison.Ordinal) ||
			!value.EndsWith(")/", StringComparison.Ordinal))
		{
			return Unreadable(value);
		}

		string inner = value[6..^2];

		int timezoneIndex = inner.IndexOfAny(['+', '-']);

		string millisecondsPart = timezoneIndex >= 0 ? inner[..timezoneIndex] : inner;

		return long.TryParse(millisecondsPart, NumberStyles.Integer, CultureInfo.InvariantCulture, out long milliseconds)
			&& milliseconds is > -62_135_596_800_000 and < 253_402_300_800_000
				? DateTimeOffset.FromUnixTimeMilliseconds(milliseconds)
				: Unreadable(value);
	}

	private static DateTimeOffset? Unreadable(string value)
	{
		DiagnosticLog.Write($"[VVO] unreadable date left out: {value}");

		return null;
	}

	public override void Write(Utf8JsonWriter writer, DateTimeOffset? value, JsonSerializerOptions options)
	{
		if (value is null)
		{
			writer.WriteNullValue();
			return;
		}

		long milliseconds = value.Value.ToUnixTimeMilliseconds();

		writer.WriteStringValue($"/Date({milliseconds}+0000)/");
	}
}