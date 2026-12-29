using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using DDjourneys.Core.Models;
using DDjourneys.Core.Serialization;
using DDjourneys.Core.Tracking;

namespace DDjourneys.Tracking.Schutzengel;

/// <summary>
/// The plan options object of the service (<c>planOptions</c> / <c>newOptions</c>).
/// <see cref="Type"/> is "static" (once) or "periodic" with <see cref="Weekdays"/> as English day names
/// ("Monday" ...); a static plan sends <c>weekdays: null</c>. DVB's site asks for a login before a plan
/// repeats; whether the service takes a repeating plan from an anonymous account is not verified.
/// </summary>
internal sealed record SchutzengelOptions(string Type, IReadOnlyList<string>? Weekdays, bool StartActive,
	int StartLeadSeconds, bool Change, bool Problem)
{
	public static SchutzengelOptions Default { get; } = new("static", null, true, 300, true, true);

	public bool IsPeriodic => string.Equals(Type, "periodic", StringComparison.OrdinalIgnoreCase);

	/// <summary>How long before the first departure monitoring counts as "active".</summary>
	public TimeSpan StartLead =>
		StartActive ? TimeSpan.FromSeconds(Math.Max(0, StartLeadSeconds)) : TimeSpan.Zero;

	public JsonObject ToPayload() =>
		new()
		{
			["attentions"] =
				new JsonObject
				{
					["start"] =
						new JsonObject { ["timeBeforeSeconds"] = StartLeadSeconds, ["active"] = StartActive },
					["change"] = Change,
					["problem"] = Problem
				},
			["type"] = Type,
			["weekdays"] = Weekdays is null ? null : Wire.Array(Weekdays.Select(day => (JsonNode?)day))
		};

	public WatchOptions ToWatchOptions() =>
		new(StartActive, Math.Max(1, StartLeadSeconds / 60), Change, Problem, RepeatDays());

	private List<DayOfWeek>? RepeatDays()
	{
		if (!IsPeriodic || Weekdays is null) return null;

		List<DayOfWeek> days = [];

		foreach (string name in Weekdays)
		{
			if (Enum.TryParse(name, ignoreCase: true, out DayOfWeek day) && Enum.IsDefined(day) && !days.Contains(day))
			{
				days.Add(day);
			}
		}

		return days.Count > 0 ? days : null;
	}

	public SchutzengelOptions With(WatchOptions options)
	{
		return this with
		{
			StartActive = options.StartAlert,
			StartLeadSeconds = Math.Max(1, options.StartLeadMinutes) * 60,
			Change = options.ChangeAlert,
			Problem = options.ProblemAlert,
			Type = options.Weekdays is { Count: > 0 } ? "periodic" : "static",
			Weekdays = options.Weekdays is { Count: > 0 } days ? (List<string>)[.. days.Select(day => day.ToString())] : null
		};
	}

	public static SchutzengelOptions Parse(JsonElement element)
	{
		if (element.ValueKind != JsonValueKind.Object) return Default;

		bool startActive = Default.StartActive;
		int lead = Default.StartLeadSeconds;
		bool change = Default.Change;
		bool problem = Default.Problem;

		if (element.TryGetProperty("attentions", out JsonElement attentions)
			&& attentions.ValueKind == JsonValueKind.Object)
		{
			change = ReadBool(attentions, "change", change);
			problem = ReadBool(attentions, "problem", problem);

			if (attentions.TryGetProperty("start", out JsonElement start)
				&& start.ValueKind == JsonValueKind.Object)
			{
				startActive = ReadBool(start, "active", startActive);

				if (start.TryGetProperty("timeBeforeSeconds", out JsonElement seconds)
					&& seconds.ValueKind == JsonValueKind.Number
					&& seconds.TryGetInt32(out int value))
				{
					lead = value;
				}
			}
		}

		string type =
			SchutzengelPlanList.ReadString(element, "type") is { Length: > 0 } text ? text : Default.Type;

		List<string>? weekdays = null;

		if (element.TryGetProperty("weekdays", out JsonElement days) && days.ValueKind == JsonValueKind.Array)
		{
			weekdays = [];

			foreach (JsonElement day in days.EnumerateArray())
			{
				if (day.ValueKind == JsonValueKind.String && day.GetString() is { } name)
				{
					weekdays.Add(name);
				}
			}
		}

		return new SchutzengelOptions(type, weekdays, startActive, lead, change, problem);
	}

	private static bool ReadBool(JsonElement element, string name, bool fallback) =>
		element.TryGetProperty(name, out JsonElement value)
		&& value.ValueKind is JsonValueKind.True or JsonValueKind.False ? value.GetBoolean() : fallback;
}

/// <summary>One entry of <c>plansMinimal</c>.</summary>
internal sealed record SchutzengelPlanInfo(string PlanId, string? ActiveTripId, string? TripReference,
	bool Deactivated, SchutzengelOptions Options);

internal static class SchutzengelPlanList
{
	public static bool HasValidShape(JsonElement root) =>
		root.ValueKind == JsonValueKind.Array
		|| root.ValueKind == JsonValueKind.Object
			&& root.TryGetProperty("plans", out JsonElement plans)
			&& plans.ValueKind == JsonValueKind.Array;

	/// <summary>
	/// Accepts the bare array of the service as well as an object wrapping it in <c>plans</c>.
	/// Plan ids are matched exactly, never by substring.
	/// </summary>
	public static IReadOnlyList<SchutzengelPlanInfo> Parse(JsonElement root)
	{
		if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("plans", out JsonElement nested))
		{
			root = nested;
		}

		if (root.ValueKind != JsonValueKind.Array) return [];

		List<SchutzengelPlanInfo> result = [];

		foreach (JsonElement item in root.EnumerateArray())
		{
			if (item.ValueKind != JsonValueKind.Object
				|| ReadString(item, "plan_id") is not { Length: > 0 } planId)
			{
				continue;
			}

			result.Add(
				new SchutzengelPlanInfo(
					planId,
					ReadString(item, "active_trip_id"),
					ReadString(item, "trip_reference"),
					item.TryGetProperty("deactivated", out JsonElement deactivated)
						&& deactivated.ValueKind == JsonValueKind.True,
					item.TryGetProperty("planOptions", out JsonElement options)
						? SchutzengelOptions.Parse(options)
						: SchutzengelOptions.Default));
		}

		return result;
	}

	/// <summary>The creation response carries <c>planId</c>; older shapes are tolerated.</summary>
	public static string? ReadCreatedPlanId(JsonElement created)
	{
		foreach (string name in new[] { "planId", "plan_id", "id" })
		{
			if (ReadString(created, name) is { Length: > 0 } direct) return direct;

			if (created.ValueKind == JsonValueKind.Object
				&& created.TryGetProperty("data", out JsonElement data)
				&& ReadString(data, name) is { Length: > 0 } nested)
			{
				return nested;
			}
		}

		return null;
	}

	internal static string? ReadString(JsonElement element, string name) =>
		element.ValueKind == JsonValueKind.Object
		&& element.TryGetProperty(name, out JsonElement value)
		&& value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}

internal enum SchutzengelNoticeSeverity
{
	Information,
	ConnectionRisk,
	Cancellation
}

internal sealed record SchutzengelNotice(string Title, string Message, DateTimeOffset? Time)
{
	private static readonly string[] CancellationWords = ["fällt aus", "fallen aus", "ausfall", "entfällt", "entfallen", "cancel"];
	private static readonly string[] LiftWords = ["aufzug", "aufzüge", "fahrstuhl", "fahrstühle", "rolltreppe", "elevator", "escalator"];
	private static readonly string[] ConnectionWords = ["anschluss", "umstieg", "connection", "transfer"];
	private static readonly string[] RiskWords = ["gefährdet", "verpasst", "endanger", "missed", "at risk"];

	// Computed once: every render pass reads them.
	public string Text { get; } = Compose(Title, Message);

	/// <summary>Tells notices apart by what they say; stored for one that was swiped away.</summary>
	public string Key { get; } =
		string.Create(CultureInfo.InvariantCulture, $"{Time?.ToUnixTimeMilliseconds()}|{Compose(Title, Message)}");

	/// <summary>
	/// Read from the service's wording, German or English; the timeline's own connection check does not depend on it.
	/// A lift that is out of order cancels no journey.
	/// </summary>
	public SchutzengelNoticeSeverity Severity { get; } = SeverityOf(Compose(Title, Message));

	/// <summary>"Einstieg X: bitte gehen Sie zur Haltestelle X Steig 1": valid until the ride starts.</summary>
	public bool IsBoardingInstruction =>
		Severity == SchutzengelNoticeSeverity.Information && NoticePolicy.IsBoardingInstruction(Text);

	private static string Compose(string title, string message) =>
		string.IsNullOrWhiteSpace(message) ? title : string.IsNullOrWhiteSpace(title) ? message : $"{title}: {message}";

	private static SchutzengelNoticeSeverity SeverityOf(string text) =>
		ContainsAny(text, CancellationWords) && !ContainsAny(text, LiftWords) ? SchutzengelNoticeSeverity.Cancellation
			: ContainsAny(text, ConnectionWords) && ContainsAny(text, RiskWords) ? SchutzengelNoticeSeverity.ConnectionRisk
			: SchutzengelNoticeSeverity.Information;

	private static bool ContainsAny(string text, string[] phrases) =>
		phrases.Any(phrase => text.Contains(phrase, StringComparison.OrdinalIgnoreCase));
}

internal static class SchutzengelNotices
{
	/// <summary>Chronological; entries without a usable shape are skipped.</summary>
	public static IReadOnlyList<SchutzengelNotice> Parse(JsonElement root)
	{
		if (root.ValueKind != JsonValueKind.Array) return [];

		List<SchutzengelNotice> result = [];

		foreach (JsonElement item in root.EnumerateArray())
		{
			if (item.ValueKind != JsonValueKind.Object) continue;

			string title = SchutzengelPlanList.ReadString(item, "title") ?? string.Empty;
			string message = SchutzengelPlanList.ReadString(item, "message") ?? string.Empty;

			if (title.Length == 0 && message.Length == 0) continue;

			item.TryGetProperty("notificationTime", out JsonElement time);

			result.Add(new SchutzengelNotice(title, message, SchutzengelTime.Read(time)));
		}

		return
			(List<SchutzengelNotice>)
			[.. result.OrderBy(notice => notice.Time ?? DateTimeOffset.MinValue)];
	}
}

/// <summary>Timestamps arrive as epoch milliseconds, occasionally as seconds, ISO or Microsoft JSON dates.</summary>
internal static class SchutzengelTime
{
	private const long MillisecondsThreshold = 100_000_000_000;

	public static DateTimeOffset? Read(JsonElement value)
	{
		switch (value.ValueKind)
		{
			case JsonValueKind.Number:
				if (value.TryGetInt64(out long epoch)) return FromEpoch(epoch);

				return value.TryGetDouble(out double fractional) ? FromEpoch((long)fractional) : null;

			case JsonValueKind.String:
				string? text = value.GetString();

				if (long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out long parsedEpoch))
				{
					return FromEpoch(parsedEpoch);
				}

				// Microsoft JSON date as the VVO WebAPI writes it: /Date(1512770460000+0100)/
				if (text is { Length: > 8 }
					&& text.StartsWith("/Date(", StringComparison.Ordinal)
					&& text.EndsWith(")/", StringComparison.Ordinal))
				{
					string inner = text[6..^2];
					int zone = inner.IndexOfAny(['+', '-'], 1);

					if (long.TryParse(zone > 0 ? inner[..zone] : inner, NumberStyles.Integer,
						CultureInfo.InvariantCulture, out long wcfEpoch))
					{
						return FromEpoch(wcfEpoch);
					}
				}

				return DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture,
					DateTimeStyles.AssumeUniversal, out DateTimeOffset parsed) ? parsed : null;

			default:
				return null;
		}
	}

	public static DateTimeOffset? FromEpoch(long epoch)
	{
		try
		{
			return DateTimeOffset.FromUnixTimeMilliseconds(
				Math.Abs(epoch) > MillisecondsThreshold ? epoch : epoch * 1000);
		}
		catch (ArgumentOutOfRangeException)
		{
			return null;
		}
	}

	/// <summary>Offset to add to the local clock to get server time, or null if unreadable.</summary>
	public static TimeSpan? ReadServerOffset(JsonElement root, DateTimeOffset localNow)
	{
		if (root.ValueKind == JsonValueKind.Object)
		{
			foreach (string name in new[] { "serverTime", "server_time", "timestamp", "time" })
			{
				if (root.TryGetProperty(name, out JsonElement nested) && Read(nested) is { } found)
				{
					return found - localNow;
				}
			}

			return null;
		}

		return Read(root) is { } time ? time - localNow : null;
	}
}

/// <summary>What the overview page shows about a plan, taken from its stored raw connection.</summary>
internal sealed record SchutzengelRawSummary(string Origin, string Destination, DateTimeOffset? Departure,
	DateTimeOffset? Arrival, IReadOnlyList<string> Lines, string? Fingerprint,
	IReadOnlyList<bool>? EnsuredChanges = null);

internal static class SchutzengelRawSummaryParser
{
	private const int TransportationCategoryMot = 0;

	// MOT types that are not rides (hailed shared taxi, taxi, walking).
	private static readonly HashSet<int> IndividualMotTypes = [16, 17, 19];

	/// <summary>Reads the <c>planRawData</c> response (<c>{ raw_data, polyline }</c>).</summary>
	public static SchutzengelRawSummary? ParsePlanRawData(JsonElement response)
	{
		if (response.ValueKind != JsonValueKind.Object
			|| !response.TryGetProperty("raw_data", out JsonElement raw))
		{
			return null;
		}

		if (raw.ValueKind == JsonValueKind.String && raw.GetString() is { Length: > 0 } text)
		{
			try
			{
				using JsonDocument document = JsonDocument.Parse(text);
				return ParseConnection(document.RootElement);
			}
			catch (JsonException)
			{
				return null;
			}
		}

		return ParseConnection(raw);
	}

	/// <summary>Reads a VVO connection object (the <c>rawData</c> of a plan).</summary>
	public static SchutzengelRawSummary? ParseConnection(JsonElement connection)
	{
		if (connection.ValueKind != JsonValueKind.Object
			|| !connection.TryGetProperty("partialConnections", out JsonElement partials)
			|| partials.ValueKind != JsonValueKind.Array)
		{
			return null;
		}

		List<(JsonElement Partial, JsonElement Nodes, bool Ride)> movements = [];

		foreach (JsonElement partial in partials.EnumerateArray())
		{
			if (partial.ValueKind != JsonValueKind.Object
				|| !partial.TryGetProperty("nodes", out JsonElement nodes)
				|| nodes.ValueKind != JsonValueKind.Array
				|| nodes.GetArrayLength() == 0)
			{
				continue;
			}

			int category = TransportationCategoryMot;
			int type = 0;

			if (partial.TryGetProperty("mot", out JsonElement mot) && mot.ValueKind == JsonValueKind.Object)
			{
				if (mot.TryGetProperty("category", out JsonElement categoryElement)
					&& categoryElement.ValueKind == JsonValueKind.Number
					&& categoryElement.TryGetInt32(out int parsedCategory))
				{
					category = parsedCategory;
				}

				if (mot.TryGetProperty("type", out JsonElement typeElement)
					&& typeElement.ValueKind == JsonValueKind.Number
					&& typeElement.TryGetInt32(out int parsedType))
				{
					type = parsedType;
				}
			}

			if (category != TransportationCategoryMot) continue;

			movements.Add((partial, nodes, !IndividualMotTypes.Contains(type)));
		}

		if (movements.Count == 0) return null;

		JsonElement firstNode = movements[0].Nodes[0];
		JsonElement lastNodes = movements[^1].Nodes;
		JsonElement lastNode = lastNodes[lastNodes.GetArrayLength() - 1];

		List<string> lines = [];

		foreach ((JsonElement partial, _, bool ride) in movements)
		{
			if (ride
				&& partial.TryGetProperty("line", out JsonElement line)
				&& SchutzengelPlanList.ReadString(line, "name") is { Length: > 0 } name
				&& !lines.Contains(name))
			{
				lines.Add(name);
			}
		}

		var rides = movements.Where(movement => movement.Ride).ToList();

		// Per change between two consecutive rides: does the provider ensure it (the next vehicle waits)?
		List<bool> ensured = [];

		bool? change = null;

		foreach ((JsonElement partial, _, bool ride) in movements)
		{
			if (ride)
			{
				if (change is { } before) ensured.Add(before);

				change = false;
			}

			if (change == false) change = HasEnsuredTransition(partial);
		}

		string? fingerprint = null;

		if (rides.Count > 0)
		{
			JsonElement rideFirst = rides[0].Nodes[0];
			JsonElement rideNodes = rides[^1].Nodes;
			JsonElement rideLast = rideNodes[rideNodes.GetArrayLength() - 1];

			fingerprint =
				JourneyIdentity.Compose(
					ReadTime(rideFirst, "departureDateTime")?.ToUnixTimeMilliseconds(),
					ReadTime(rideLast, "arrivalDateTime")?.ToUnixTimeMilliseconds(),
					rides.Select(
						ride =>
							ride.Partial.TryGetProperty("line", out JsonElement rideLine)
								? SchutzengelPlanList.ReadString(rideLine, "name")
								: null));
		}

		return new SchutzengelRawSummary(
			StopLabel.Compose(SchutzengelPlanList.ReadString(firstNode, "name"),
				SchutzengelPlanList.ReadString(firstNode, "city")),
			StopLabel.Compose(SchutzengelPlanList.ReadString(lastNode, "name"),
				SchutzengelPlanList.ReadString(lastNode, "city")),
			ReadTime(firstNode, "departureDateTime") ?? ReadTime(firstNode, "arrivalDateTime"),
			ReadTime(lastNode, "arrivalDateTime") ?? ReadTime(lastNode, "departureDateTime"),
			lines,
			fingerprint,
			ensured);
	}

	/// <summary>A transition section of type "ensured connection" (wire code 12) follows this movement.</summary>
	private static bool HasEnsuredTransition(JsonElement partial)
	{
		if (!partial.TryGetProperty("transitions", out JsonElement transitions)
			|| transitions.ValueKind != JsonValueKind.Array)
		{
			return false;
		}

		foreach (JsonElement transition in transitions.EnumerateArray())
		{
			if (transition.ValueKind == JsonValueKind.Object
				&& transition.TryGetProperty("sections", out JsonElement sections)
				&& sections.ValueKind == JsonValueKind.Array)
			{
				foreach (JsonElement section in sections.EnumerateArray())
				{
					if (section.ValueKind == JsonValueKind.Object
						&& section.TryGetProperty("type", out JsonElement type)
						&& type.ValueKind == JsonValueKind.Number
						&& type.TryGetInt32(out int code)
						&& code == SchutzengelWireCodes.TransitionTypeEnsuredConnection)
					{
						return true;
					}
				}
			}
		}

		return false;
	}

	private static DateTimeOffset? ReadTime(JsonElement node, string name) =>
		node.ValueKind == JsonValueKind.Object
		&& node.TryGetProperty(name, out JsonElement value) ? SchutzengelTime.Read(value) : null;
}
