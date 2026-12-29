using System.Buffers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DDjourneys.Core.Serialization;

/// <summary>
/// Reflection-free JSON building (trim and AOT safe): wire objects are <see cref="JsonObject"/> trees
/// instead of anonymous types, whose members the trimmer removes.
/// </summary>
public static class Wire
{
	public static JsonArray Array(IEnumerable<JsonNode?> items)
	{
		var result = new JsonArray();

		foreach (JsonNode? item in items)
		{
			result.Add(item);
		}

		return result;
	}

	public static JsonArray Array(params JsonNode?[] items) => Array((IEnumerable<JsonNode?>)items);

	/// <summary>Removes the named members when they are null (an absent member, not a JSON null).</summary>
	public static JsonObject WithoutNulls(this JsonObject node, params string[] names)
	{
		foreach (string name in names)
		{
			if (node.TryGetPropertyValue(name, out JsonNode? value) && value is null)
			{
				node.Remove(name);
			}
		}

		return node;
	}

	/// <summary>JSON text written straight into a buffer: for payloads too large or too frequent for a tree.</summary>
	public static string Text(Action<Utf8JsonWriter> write)
	{
		var buffer = new ArrayBufferWriter<byte>();

		using (var writer = new Utf8JsonWriter(buffer))
		{
			write(writer);
		}

		return Encoding.UTF8.GetString(buffer.WrittenSpan);
	}

	/// <summary>{"name": value}</summary>
	public static string Single(string name, string value) =>
		new JsonObject { [name] = value }.ToJsonString();
}
