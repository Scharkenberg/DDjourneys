using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using DDjourneys.Core.Api;
using DDjourneys.Core.Diagnostics;
using DDjourneys.Core.Models;
using DDjourneys.Core.Providers.Vvo.Models;
using DDjourneys.Core.Providers.Vvo.Requests;
using DDjourneys.Core.Providers.Vvo.Serialization;

namespace DDjourneys.Core.Providers.Vvo;

/// <summary>Provides access to the VVO WebAPI.</summary>
public sealed class VvoApiClient(ApiClient apiClient)
{
	private const string BaseUrl = InterfaceSchemas.VvoWebApiUrl;

	/// <summary>
	/// Finds the stops around a GK4 point (PointFinder "coord:" query; stops assigned to the point come first).
	/// </summary>
	public Task<VvoPointResponse?> FindPointsByCoordinatesAsync(double easting, double northing,
		TimeSpan? timeout = null, CancellationToken cancellationToken = default) => FindPointsAsync(
			FormattableString.Invariant($"coord:{Math.Round(easting):F0}:{Math.Round(northing):F0}"),
			new VvoPointFinderOptions { Limit = 10, StopsOnly = false, AssignedStops = true }, timeout,
			cancellationToken);

	/// <summary>Searches for places (GET tr/pointfinder).</summary>
	public async Task<VvoPointResponse?> FindPointsAsync(string query, VvoPointFinderOptions options,
		TimeSpan? timeout, CancellationToken cancellationToken)
	{
		string requestUri =
			$"{BaseUrl}/tr/pointfinder" +
			$"?query={Uri.EscapeDataString(query)}" +
			$"&limit={Math.Clamp(options.Limit, 1, 100)}" +
			$"&stopsOnly={Flag(options.StopsOnly)}" +
			(options.AssignedStops ? "&assignedstops=true" : string.Empty) + "&format=json";

		string json = await apiClient.GetAsync(requestUri, timeout, cancellationToken).ConfigureAwait(false);

		return ReadAnswer(json, VvoJsonContext.Default.VvoPointResponse);
	}

	private static string Flag(bool value) => value ? "true" : "false";

	/// <summary>Searches for journeys using the VVO trip planner.</summary>
	public Task<VvoTripResponse?> GetTripsAsync(VvoTripRequest request, TimeSpan? timeout = null,
		CancellationToken cancellationToken = default) => PostAsync("tr/trips", request,
			VvoJsonContext.Default.VvoTripRequest, VvoJsonContext.Default.VvoTripResponse, timeout, cancellationToken);

	/// <summary>Gets earlier or later connections from a VVO trip-planning session.</summary>
	public Task<VvoTripResponse?> GetPreviousNextTripsAsync(VvoPrevNextRequest request,
		TimeSpan? timeout = null, CancellationToken cancellationToken = default) => PostAsync("tr/prevnext",
			request, VvoJsonContext.Default.VvoPrevNextRequest, VvoJsonContext.Default.VvoTripResponse, timeout,
			cancellationToken);

	/// <summary>Departure monitor: departures (or arrivals) at a stop.</summary>
	public Task<VvoDepartureResponse?> GetDeparturesAsync(VvoDepartureRequest request,
		TimeSpan? timeout = null, CancellationToken cancellationToken = default) => PostAsync("dm", request,
			VvoJsonContext.Default.VvoDepartureRequest, VvoJsonContext.Default.VvoDepartureResponse, timeout,
			cancellationToken);

	/// <summary>One way of asking dm/trip; the wire format of "time" is what differs.</summary>
	private sealed record RunAttempt(string Label, string Uri, string? Body);

	/// <summary>The form the service has answered: from then on the only one asked.</summary>
	private string? _runLabel;

	/// <summary>
	/// The ways to ask for the course of a run: the GET form the dvb-fahrplan app uses (UTC milliseconds, "-0000"), then
	/// the documented POST with the date as the server itself writes it (escaped slashes), as ISO 8601, and as plain
	/// "/Date()/" with the offset of the provider zone.
	/// </summary>
	private IReadOnlyList<RunAttempt> RunAttempts(string tripId, string stopId, bool isArrival, DateTimeOffset time,
		bool mapData)
	{
		long ms = time.ToUnixTimeMilliseconds();
		TimeSpan offset = ProviderTime.Zone.GetUtcOffset(time);

		string Json(string timeJson) =>
			"{\"tripid\":" + JsonSerializer.Serialize(tripId, VvoJsonContext.Default.String)
			+ ",\"time\":\"" + timeJson
			+ "\",\"stopid\":" + JsonSerializer.Serialize(stopId, VvoJsonContext.Default.String)
			+ ",\"isarrival\":" + Flag(isArrival) + ",\"mapdata\":" + Flag(mapData) + ",\"format\":\"json\"}";

		string get =
			$"{BaseUrl}/dm/trip?format=json&time={Uri.EscapeDataString($"/Date({ms}-0000)/")}"
			+ $"&tripId={Uri.EscapeDataString(tripId)}&stopId={Uri.EscapeDataString(stopId)}"
			+ $"&isarrival={Flag(isArrival)}&mapdata={Flag(mapData)}";

		string post = $"{BaseUrl}/dm/trip";

		RunAttempt[] attempts =
		[
			new("get-utc", get, null),
			new("post-escaped", post, Json($"\\/Date({ms}+0000)\\/")),
			new("post-iso", post, Json(IsoUtc(time))),
			new("post-plain", post, Json($"/Date({ms}+{offset:hhmm})/"))
		];

		return _runLabel is { } known ? [.. attempts.Where(attempt => attempt.Label == known)] : attempts;
	}

	/// <summary>The form of a time the departure monitor and the PDF read; one they cannot read is answered with now.</summary>
	internal static string IsoUtc(DateTimeOffset time) =>
		time.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);

	/// <summary>
	/// The run of a departure, when <paramref name="accept"/> takes the answer. A service that cannot be reached is a
	/// failure at once, not a run that does not exist.
	/// </summary>
	public async Task<VvoRunResponse?> GetDepartureRunAsync(string tripId, string stopId, bool isArrival,
		DateTimeOffset time, bool mapData, Func<VvoRunResponse, bool> accept, TimeSpan? timeout = null,
		CancellationToken cancellationToken = default)
	{
		foreach (RunAttempt attempt in RunAttempts(tripId, stopId, isArrival, time, mapData))
		{
			DiagnosticLog.Write($"[VVO run] try '{attempt.Label}': {attempt.Uri} {attempt.Body}");

			try
			{
				string json =
					attempt.Body is { } body
						? await apiClient.PostJsonAsync(attempt.Uri, body, timeout, cancellationToken).ConfigureAwait(false)
						: await apiClient.GetAsync(attempt.Uri, timeout, cancellationToken).ConfigureAwait(false);

				if (ReadAnswer(json, VvoJsonContext.Default.VvoRunResponse) is { } response && accept(response))
				{
					DiagnosticLog.Write($"[VVO run] '{attempt.Label}': OK, {response.Stops.Count} stops, status {response.Status?.Code}");

					_runLabel = attempt.Label;

					return response;
				}

				DiagnosticLog.Write($"[VVO run] '{attempt.Label}': not the run asked for: {Head(json)}");
			}
			catch (ApiException ex) when (!ex.IsUnreachable)
			{
				DiagnosticLog.Write($"[VVO run] '{attempt.Label}': failed, status {ex.StatusCode?.ToString() ?? "none"}: {Head(ex.ResponseBody ?? ex.Message)}");
			}
		}

		return null;
	}

	/// <summary>
	/// An answer that is no JSON of the expected shape (a maintenance page in HTML, an empty or cut-off body) is a failed
	/// request like a 5xx, not a parsing error for the caller: it becomes an <see cref="ApiException"/>.
	/// </summary>
	internal static T? Read<T>(string json, JsonTypeInfo<T> info)
	{
		try
		{
			return JsonSerializer.Deserialize(json, info);
		}
		catch (JsonException ex)
		{
			DiagnosticLog.Write($"[VVO] unreadable answer ({ex.Message}): {Head(json)}");

			throw new ApiException(string.Empty, null, true, Head(json), ex);
		}
	}

	private static string Head(string text)
	{
		string flat = text.ReplaceLineEndings(" ");

		return flat[..Math.Min(flat.Length, 400)];
	}

	/// <summary>The connection with one leg replaced by an earlier or later alternative.</summary>
	public Task<VvoTripResponse?> GetLegAlternativeAsync(VvoPrevNextMoveRequest request,
		TimeSpan? timeout = null, CancellationToken cancellationToken = default) =>
		PostAsync("tr/prevnextmove", request, VvoJsonContext.Default.VvoPrevNextMoveRequest,
			VvoJsonContext.Default.VvoTripResponse, timeout, cancellationToken);

	/// <summary>Route changes and network notices.</summary>
	public Task<VvoRouteChangesResponse?> GetRouteChangesAsync(VvoRouteChangesRequest request,
		TimeSpan? timeout = null, CancellationToken cancellationToken = default) => PostAsync("rc", request,
			VvoJsonContext.Default.VvoRouteChangesRequest, VvoJsonContext.Default.VvoRouteChangesResponse,
			timeout, cancellationToken);

	/// <summary>Lines that serve a stop.</summary>
	public Task<VvoStopLinesResponse?> GetStopLinesAsync(string stopId, TimeSpan? timeout = null,
		CancellationToken cancellationToken = default) =>
		PostAsync("stt/lines", new VvoStopLinesRequest { StopId = stopId },
			VvoJsonContext.Default.VvoStopLinesRequest, VvoJsonContext.Default.VvoStopLinesResponse, timeout,
			cancellationToken);

	/// <summary>Map markers inside a box of GK4 coordinates.</summary>
	public Task<VvoMapPinsResponse?> GetMapPinsAsync(VvoMapPinsRequest request, TimeSpan? timeout = null,
		CancellationToken cancellationToken = default) => PostAsync("map/pins", request,
			VvoJsonContext.Default.VvoMapPinsRequest, VvoJsonContext.Default.VvoMapPinsResponse, timeout,
			cancellationToken);

	/// <summary>The tariff zone polygons, read and as the service wrote them (about 430 KB, never compressed): kept on disk.</summary>
	public async Task<(VvoMapPolygonsResponse? Polygons, string Json)> GetTariffPolygonsAsync(TimeSpan timeout,
		CancellationToken cancellationToken)
	{
		string json = await apiClient.PostJsonAsync($"{BaseUrl}/map/polygons",
			JsonSerializer.Serialize(new VvoMapPolygonsRequest(), VvoJsonContext.Default.VvoMapPolygonsRequest),
			timeout, cancellationToken).ConfigureAwait(false);

		return (ReadAnswer(json, VvoJsonContext.Default.VvoMapPolygonsResponse), json);
	}

	/// <summary>Reads the stored polygon answer.</summary>
	public static VvoMapPolygonsResponse? ParseTariffPolygons(string json) =>
		JsonSerializer.Deserialize(json, VvoJsonContext.Default.VvoMapPolygonsResponse);

	/// <summary>One way of asking for the PDF: a label for the log and the address.</summary>
	public sealed record VvoPdfAttempt(string Label, Uri Uri);

	/// <summary>
	/// The ways to ask for the PDF (GET tr/trippdf), from the full request down to the exact shape of the
	/// documented example. Identical addresses are listed once.
	/// </summary>
	public static IReadOnlyList<VvoPdfAttempt> BuildTripPdfAttempts(string routeId, string sessionId,
		string origin, string destination, DateTimeOffset time, bool isArrivalTime, string? via,
		VvoStandardSettings standardSettings, VvoMobilitySettings mobilitySettings)
	{
		List<(string Key, string Value)> parameters =
		[
			("id", routeId),
			("origin", origin),
			("destination", destination),
			("sessionid", sessionId),
			("time", IsoUtc(time)),
			("isarrivaltime", Flag(isArrivalTime))
		];

		if (!string.IsNullOrWhiteSpace(via))
		{
			parameters.Add(("via", via));
		}

		parameters.Add(("mobilitysettings", JsonSerializer.Serialize(mobilitySettings, VvoJsonContext.Default.VvoMobilitySettings)));
		parameters.Add(("standardSettings", JsonSerializer.Serialize(standardSettings, VvoJsonContext.Default.VvoStandardSettings)));
		parameters.Add(("numberprev", "0"));
		parameters.Add(("numbernext", "0"));
		parameters.Add(("format", "json"));

		static string Query(IEnumerable<(string Key, string Value)> items, bool rawColon) =>
			string.Join(
				"&",
				items.Select(
					item =>
					{
						string escaped = Uri.EscapeDataString(item.Value);

						return $"{item.Key}={(rawColon && item.Key == "sessionid" ? escaped.Replace("%3A", ":") : escaped)}";
					}));

		IEnumerable<(string Key, string Value)> Without(params string[] keys) =>
			parameters.Where(item => !keys.Contains(item.Key, StringComparer.OrdinalIgnoreCase));

		(string Label, string Query)[] steps =
		[
			("full", Query(parameters, false)),
			("without standardSettings", Query(Without("standardSettings"), false)),
			("without standardSettings, mobilitysettings", Query(Without("standardSettings", "mobilitysettings"), false)),
			("documented shape (also without via)", Query(Without("standardSettings", "mobilitysettings", "via"), false)),
			("documented shape, raw colon in sessionid", Query(Without("standardSettings", "mobilitysettings", "via"), true))
		];

		return
			[.. steps.DistinctBy(step => step.Query)
				.Select(step => new VvoPdfAttempt(step.Label, new Uri($"{BaseUrl}/tr/trippdf?{step.Query}")))];
	}

	/// <summary>
	/// Tries the attempts in order and returns the first answer that is a PDF; null when none is.
	/// Every attempt (parameters, status, media type, size, start of a non-PDF body) goes to the diagnostic log.
	/// </summary>
	public async Task<byte[]?> DownloadTripPdfAsync(IReadOnlyList<VvoPdfAttempt> attempts,
		TimeSpan? timeout = null, CancellationToken cancellationToken = default)
	{
		foreach (VvoPdfAttempt attempt in attempts)
		{
			DiagnosticLog.Write($"[VVO PDF] try '{attempt.Label}': {attempt.Uri}");

			try
			{
				(byte[] content, string? mediaType) =
					await apiClient
						.GetBytesAsync(
							attempt.Uri.AbsoluteUri,
							"application/pdf, */*",
							timeout,
							cancellationToken: cancellationToken).ConfigureAwait(false);

				if (content.AsSpan().StartsWith("%PDF"u8))
				{
					DiagnosticLog.Write($"[VVO PDF] '{attempt.Label}': OK, {content.Length} bytes, {mediaType}");

					return content;
				}

				string start = Head(Encoding.UTF8.GetString(content, 0, Math.Min(content.Length, 400)));

				DiagnosticLog.Write($"[VVO PDF] '{attempt.Label}': 200 but not a PDF ({mediaType}, {content.Length} bytes): {start}");
			}
			catch (ApiException ex) when (!ex.IsUnreachable)
			{
				DiagnosticLog.Write($"[VVO PDF] '{attempt.Label}': failed, status {ex.StatusCode?.ToString() ?? "none"}: {Head(ex.ResponseBody ?? string.Empty)} {ex.Detail}");
			}
		}

		return null;
	}

	private async Task<TResponse?> PostAsync<TRequest, TResponse>(string path, TRequest request,
		JsonTypeInfo<TRequest> requestInfo, JsonTypeInfo<TResponse> responseInfo, TimeSpan? timeout,
		CancellationToken cancellationToken)
		where TResponse : class, IVvoAnswer
	{
		string json = await apiClient.PostJsonAsync($"{BaseUrl}/{path}",
			JsonSerializer.Serialize(request, requestInfo), timeout, cancellationToken).ConfigureAwait(false);

		return ReadAnswer(json, responseInfo);
	}

	/// <summary>The answer, once its own status says that the request worked.</summary>
	private static T? ReadAnswer<T>(string json, JsonTypeInfo<T> info)
		where T : class, IVvoAnswer
	{
		T? answer = Read(json, info);

		if (answer?.Status is not { } status || status.Code is "Ok" or "NoData") return answer;

		throw new ApiException(string.IsNullOrWhiteSpace(status.Message) ? string.Empty : status.Message,
			isTransient: status.Code?.Contains("Server", StringComparison.OrdinalIgnoreCase) == true);
	}
}
