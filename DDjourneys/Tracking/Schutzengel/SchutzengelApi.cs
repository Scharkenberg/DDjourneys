using DDjourneys.Core.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using DDjourneys.Core.Serialization;

namespace DDjourneys.Tracking.Schutzengel;

/// <summary>A parsed response together with the status code the protocol keys on.</summary>
internal sealed partial class SchutzengelResponse(HttpStatusCode statusCode, JsonDocument json) : IDisposable
{
	public HttpStatusCode StatusCode { get; } = statusCode;

	public JsonDocument Json { get; } = json;

	public JsonElement Root => Json.RootElement;

	public void Dispose() => Json.Dispose();
}

internal sealed class SchutzengelApi
{
	private const string BaseUrl =
		InterfaceSchemas.SchutzengelUrl;

	private const string BrowserUserAgent =
		"Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 " +
		"(KHTML, like Gecko) Chrome/156.0.0.0 Safari/537.36 Edg/156.0.0.0";

	/// <summary>One request must never hang the polling loop.</summary>
	internal static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(20);

	private static readonly SemaphoreSlim AuthenticationGate = new(1, 1);

	private readonly HttpClient _http;
	private readonly Func<CancellationToken, Task<string?>> _loadToken;
	private readonly Func<string, CancellationToken, Task> _saveToken;
	private readonly Action _removeToken;

	private volatile string? _token;

	internal SchutzengelApi(HttpClient http)
		: this(
			http,
			static _ => Task.FromResult<string?>(null),
			static (_, _) => Task.CompletedTask,
			static () => { })
	{
	}

	internal SchutzengelApi(
		HttpClient http,
		Func<CancellationToken, Task<string?>> loadToken,
		Func<string, CancellationToken, Task> saveToken,
		Action removeToken)
	{
		_http = http ?? throw new ArgumentNullException(nameof(http));
		_loadToken = loadToken ?? throw new ArgumentNullException(nameof(loadToken));
		_saveToken = saveToken ?? throw new ArgumentNullException(nameof(saveToken));
		_removeToken = removeToken ?? throw new ArgumentNullException(nameof(removeToken));
	}

	// ----- Authentication -----

	/// <summary>Uses a stored token if there is one; creates an anonymous account otherwise.</summary>
	public async Task EnsureAuthenticatedAsync(CancellationToken cancellationToken)
	{
		if (!string.IsNullOrWhiteSpace(_token))
		{
			return;
		}

		await AuthenticationGate.WaitAsync(cancellationToken).ConfigureAwait(false);

		try
		{
			if (!string.IsNullOrWhiteSpace(_token))
			{
				return;
			}

			string? stored = await _loadToken(cancellationToken).ConfigureAwait(false);

			if (!string.IsNullOrWhiteSpace(stored))
			{
				_token = stored.Trim();
				return;
			}

			string created = await CreateAccountAsync(cancellationToken).ConfigureAwait(false);

			await _saveToken(created, cancellationToken).ConfigureAwait(false);

			_token = created;

			Log("Created and persisted a new authentication token.");
		}
		finally
		{
			AuthenticationGate.Release();
		}
	}

	/// <summary>True if a token is already known locally. Never creates an account.</summary>
	public async Task<bool> HasAccountAsync(CancellationToken cancellationToken)
	{
		if (!string.IsNullOrWhiteSpace(_token))
		{
			return true;
		}

		string? stored = await _loadToken(cancellationToken).ConfigureAwait(false);

		if (string.IsNullOrWhiteSpace(stored))
		{
			return false;
		}

		_token = stored.Trim();
		return true;
	}

	public void Authenticate(string token)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(token);
		_token = token.Trim();
	}

	public Task<string> CreateAccountAsync(CancellationToken cancellationToken) =>
		CreateAccountCoreAsync(cancellationToken);

	// ----- Plans -----

	public Task<JsonDocument> CreatePlanAsync(string serializedPlan, CancellationToken cancellationToken) =>
		SendJsonAsync(HttpMethod.Post, "plans", serializedPlan, cancellationToken);

	public Task<JsonDocument> GetAllPlansAsync(CancellationToken cancellationToken) =>
		SendJsonAsync(HttpMethod.Get, "plansMinimal", null, cancellationToken);

	/// <summary>The stored raw connection and polyline of one plan.</summary>
	public Task<JsonDocument> GetPlanAsync(string planId, CancellationToken cancellationToken) =>
		SendJsonAsync(
			HttpMethod.Get,
			$"planRawData?plan_id={Uri.EscapeDataString(planId)}",
			null,
			cancellationToken,
			planId: planId,
			dataVersion: "1");

	public Task<JsonDocument> ActivateAsync(string planId, CancellationToken cancellationToken) =>
		SendJsonAsync(
			HttpMethod.Post,
			"activatePlan",
			Wire.Single("plan_id", planId),
			cancellationToken);

	public Task<JsonDocument> DeactivateAsync(string planId, CancellationToken cancellationToken) =>
		SendJsonAsync(
			HttpMethod.Post,
			"deactivatePlan",
			Wire.Single("plan_id", planId),
			cancellationToken);

	/// <summary>
	/// The reference client posts the complete options object as <c>newOptions</c>
	/// next to the plan id; the id alone changes nothing.
	/// </summary>
	public Task<JsonDocument> SetOptionsAsync(
		string planId,
		SchutzengelOptions options,
		CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(options);

		return SendJsonAsync(
			HttpMethod.Post,
			"planSetOptions",
			new JsonObject
			{
				["plan_id"] = planId,
				["newOptions"] = options.ToPayload()
			}.ToJsonString(),
			cancellationToken);
	}

	public Task<JsonDocument> DeletePlanAsync(string planId, CancellationToken cancellationToken) =>
		SendJsonAsync(
			HttpMethod.Delete,
			"plan",
			Wire.Single("plan_id", planId),
			cancellationToken);

	public Task<JsonDocument> DeleteAllPlansAsync(CancellationToken cancellationToken) =>
		SendJsonAsync(HttpMethod.Delete, "allPlans", null, cancellationToken);

	// ----- Trips -----

	/// <summary>Status 201 means "unchanged since <paramref name="dataVersion"/>"; the body is then empty.</summary>
	public Task<SchutzengelResponse> FetchRealtimeAsync(
		string tripId,
		string? dataVersion,
		int? notificationCount,
		CancellationToken cancellationToken) =>
		SendAsync(
			HttpMethod.Get,
			"planRealtime" + TripQuery(tripId, dataVersion, notificationCount),
			null,
			cancellationToken,
			tripId: tripId,
			dataVersion: dataVersion,
			notificationCount: notificationCount?.ToString(CultureInfo.InvariantCulture));

	/// <summary>
	/// Status 204 means "no new notifications". The service answers 404 (an HTML page) for a trip it keeps no
	/// notifications for: that is an answer, returned like any other, not an exception per poll.
	/// </summary>
	public Task<SchutzengelResponse> FetchNotificationsAsync(
		string tripId,
		string? dataVersion,
		int? notificationCount,
		CancellationToken cancellationToken) =>
		SendAsync(
			HttpMethod.Get,
			"notifications" + TripQuery(tripId, dataVersion, notificationCount),
			null,
			cancellationToken,
			tripId: tripId,
			dataVersion: dataVersion,
			notificationCount: notificationCount?.ToString(CultureInfo.InvariantCulture),
			answer: HttpStatusCode.NotFound);

	/// <summary>
	/// The reference client sends the trip id, the known data version and the known number of notifications
	/// as the query AND as headers; the service's 201/204 "nothing new" answers depend on them.
	/// </summary>
	private static string TripQuery(string tripId, string? dataVersion, int? notificationCount)
	{
		string query = $"?trip_id={Uri.EscapeDataString(tripId)}";

		if (dataVersion is not null)
		{
			query += $"&data_version={Uri.EscapeDataString(dataVersion)}";
		}

		if (notificationCount is { } count)
		{
			query += $"&notification_count={count.ToString(CultureInfo.InvariantCulture)}";
		}

		return query;
	}

	public Task<JsonDocument> GetRealtimeAsync(string tripId, CancellationToken cancellationToken) =>
		GetRealtimeAsync(tripId, null, null, cancellationToken);

	public async Task<JsonDocument> GetRealtimeAsync(
		string tripId,
		string? dataVersion,
		int? notificationCount,
		CancellationToken cancellationToken) =>
		(await FetchRealtimeAsync(tripId, dataVersion, notificationCount, cancellationToken)
			.ConfigureAwait(false)).Json;

	public Task<JsonDocument> GetNotificationsAsync(string tripId, CancellationToken cancellationToken) =>
		GetNotificationsAsync(tripId, null, null, cancellationToken);

	public async Task<JsonDocument> GetNotificationsAsync(
		string tripId,
		string? dataVersion,
		int? notificationCount,
		CancellationToken cancellationToken) =>
		(await FetchNotificationsAsync(tripId, dataVersion, notificationCount, cancellationToken)
			.ConfigureAwait(false)).Json;

	/// <summary>The service answers with the bare epoch milliseconds, which is valid JSON.</summary>
	public Task<JsonDocument> GetServerTimeAsync(CancellationToken cancellationToken) =>
		SendJsonAsync(HttpMethod.Get, "serverTime", null, cancellationToken);

	// ----- Push registration (kept for parity with the reference client) -----

	/// <summary>The reference client's application id ("APP_ID" of its config); the push endpoints take it with the token.</summary>
	public const string ReferenceAppId = "dvb_web";

	public Task<JsonDocument> RegisterFirebaseAsync(string token, CancellationToken cancellationToken, string appId = ReferenceAppId) =>
		SendJsonAsync(
			HttpMethod.Post,
			"register-firebase",
			new JsonObject { ["token"] = token, ["app_id"] = appId }.ToJsonString(),
			cancellationToken);

	public Task<JsonDocument> UnregisterFirebaseAsync(string token, CancellationToken cancellationToken, string appId = ReferenceAppId) =>
		SendJsonAsync(
			HttpMethod.Post,
			"unregister-firebase",
			new JsonObject { ["token"] = token, ["app_id"] = appId }.ToJsonString(),
			cancellationToken);

	// ----- Transport -----

	private async Task<string> CreateAccountCoreAsync(CancellationToken cancellationToken)
	{
		using HttpRequestMessage request = CreateRequest(HttpMethod.Post, "api/create-account");

		request.Content = new StringContent("{}", Encoding.UTF8, "application/json");
		request.Headers.Accept.ParseAdd("application/json, text/plain, */*");

		LogRequest(request.Method, "api/create-account", "{}");

		using CancellationTokenSource timeout = CreateTimeout(cancellationToken);

		string body;
		HttpStatusCode status;

		try
		{
			using HttpResponseMessage response =
				await _http.SendAsync(request, timeout.Token).ConfigureAwait(false);

			body = await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
			status = response.StatusCode;
		}
		catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
		{
			throw TimedOut("api/create-account");
		}

		if ((int)status is < 200 or > 299)
		{
			throw new HttpRequestException(
				$"Schutzengel account creation HTTP {(int)status}: {body}",
				null,
				status);
		}

		string token = body.Trim().Trim('"').Trim();

		if (string.IsNullOrWhiteSpace(token))
		{
			throw new InvalidOperationException("Schutzengel returned an empty account token.");
		}

		return token;
	}

	private async Task<JsonDocument> SendJsonAsync(
		HttpMethod method,
		string path,
		string? body,
		CancellationToken cancellationToken,
		string? planId = null,
		string? tripId = null,
		string? dataVersion = null,
		string? notificationCount = null)
	{
		SchutzengelResponse response =
			await SendAsync(
				method, path, body, cancellationToken,
				planId, tripId, dataVersion, notificationCount).ConfigureAwait(false);

		return response.Json;
	}

	private async Task<SchutzengelResponse> SendAsync(
		HttpMethod method,
		string path,
		string? body,
		CancellationToken cancellationToken,
		string? planId = null,
		string? tripId = null,
		string? dataVersion = null,
		string? notificationCount = null,
		HttpStatusCode? answer = null)
	{
		await EnsureAuthenticatedAsync(cancellationToken).ConfigureAwait(false);

		string token = _token
			?? throw new InvalidOperationException("Schutzengel account has not been initialized.");

		(HttpStatusCode Status, string Text) result =
			await SendAuthenticatedAsync(
				method, path, body, token,
				planId, tripId, dataVersion, notificationCount, cancellationToken).ConfigureAwait(false);

		if (result.Status == HttpStatusCode.Unauthorized)
		{
			// A replaced token means a new, empty account: every followed journey of the old one would be lost. So the
			// same token gets a second chance first (a server that answers 401 once in a while is not the same as a
			// token that is refused).
			Log("Authentication rejected (401); asking again with the same token.");

			await Task.Delay(TimeSpan.FromMilliseconds(800), cancellationToken).ConfigureAwait(false);

			result =
				await SendAuthenticatedAsync(
					method, path, body, token,
					planId, tripId, dataVersion, notificationCount, cancellationToken).ConfigureAwait(false);
		}

		if (result.Status == HttpStatusCode.Unauthorized)
		{
			Log("Authentication rejected (401) twice; replacing the token once.");

			await RefreshAfterAuthenticationFailureAsync(token, cancellationToken).ConfigureAwait(false);

			string retryToken = _token
				?? throw new InvalidOperationException(
					"Schutzengel authentication recovery did not produce a token.");

			result =
				await SendAuthenticatedAsync(
					method, path, body, retryToken,
					planId, tripId, dataVersion, notificationCount, cancellationToken).ConfigureAwait(false);
		}

		if ((int)result.Status is < 200 or >= 300
			&& result.Status != answer)
		{
			throw new HttpRequestException(
				$"Schutzengel HTTP {(int)result.Status} on {method.Method} {path}: {result.Text}",
				null,
				result.Status);
		}

		return new SchutzengelResponse(result.Status, ParseBody(result.Text));
	}

	/// <summary>
	/// Any valid JSON is accepted (objects, arrays, bare numbers such as the server time).
	/// Anything else becomes a JSON string, an empty body an empty object.
	/// </summary>
	internal static JsonDocument ParseBody(string body)
	{
		string trimmed = body.Trim();

		if (trimmed.Length == 0)
		{
			return JsonDocument.Parse("{}");
		}

		// An HTML or plain-text page (error answers) is no JSON: wrapped as a string at once, not parsed and caught.
		if (trimmed[0] is not ('{' or '[' or '"' or '-' or (>= '0' and <= '9') or 't' or 'f' or 'n'))
		{
			return AsString(trimmed);
		}

		try
		{
			return JsonDocument.Parse(trimmed);
		}
		catch (JsonException)
		{
			return AsString(trimmed);
		}
	}

	private static JsonDocument AsString(string text) =>
		JsonDocument.Parse(JsonValue.Create(text)!.ToJsonString());

	private async Task RefreshAfterAuthenticationFailureAsync(
		string failedToken,
		CancellationToken cancellationToken)
	{
		await AuthenticationGate.WaitAsync(cancellationToken).ConfigureAwait(false);

		try
		{
			// Another request may have replaced the token while this one waited.
			if (!string.IsNullOrWhiteSpace(_token)
				&& !string.Equals(_token, failedToken, StringComparison.Ordinal))
			{
				return;
			}

			string? stored = await _loadToken(cancellationToken).ConfigureAwait(false);

			if (!string.IsNullOrWhiteSpace(stored)
				&& !string.Equals(stored.Trim(), failedToken, StringComparison.Ordinal))
			{
				_token = stored.Trim();
				return;
			}

			_removeToken();
			_token = null;

			string created = await CreateAccountAsync(cancellationToken).ConfigureAwait(false);

			await _saveToken(created, cancellationToken).ConfigureAwait(false);

			_token = created;

			Log("Replacement authentication token created and persisted.");
		}
		finally
		{
			AuthenticationGate.Release();
		}
	}

	private async Task<(HttpStatusCode Status, string Text)> SendAuthenticatedAsync(
		HttpMethod method,
		string path,
		string? body,
		string token,
		string? planId,
		string? tripId,
		string? dataVersion,
		string? notificationCount,
		CancellationToken cancellationToken)
	{
		using HttpRequestMessage request = CreateRequest(method, path);

		request.Headers.TryAddWithoutValidation("Authentication", $"Bearer {token}");

		if (planId is not null)
		{
			request.Headers.TryAddWithoutValidation("plan_id", planId);
		}

		if (tripId is not null)
		{
			request.Headers.TryAddWithoutValidation("trip_id", tripId);
		}

		if (dataVersion is not null)
		{
			request.Headers.TryAddWithoutValidation("data_version", dataVersion);
		}

		if (notificationCount is not null)
		{
			request.Headers.TryAddWithoutValidation("notification_count", notificationCount);
		}

		if (body is not null)
		{
			request.Content = new StringContent(body, Encoding.UTF8, "application/json");
		}

		LogRequest(method, path, body);

		// One deadline covers sending and reading the body.
		using CancellationTokenSource timeout = CreateTimeout(cancellationToken);

		try
		{
			using HttpResponseMessage response =
				await _http.SendAsync(request, timeout.Token).ConfigureAwait(false);

			string text = await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);

			return (response.StatusCode, text);
		}
		catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
		{
			throw TimedOut(path);
		}
	}

	/// <summary>
	/// A request that ran into its own time limit is a failure of the service, not a cancellation: callers
	/// treat a cancellation as "stop", and a slow answer must never stop the polling loop.
	/// </summary>
	private static TimeoutException TimedOut(string path) =>
		new($"Schutzengel {path}: no answer within {RequestTimeout.TotalSeconds:F0} s.");

	private static CancellationTokenSource CreateTimeout(CancellationToken cancellationToken)
	{
		CancellationTokenSource source = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
		source.CancelAfter(RequestTimeout);
		return source;
	}

	private static void LogRequest(HttpMethod method, string path, string? body)
	{
		const int Limit = 1500;

		// Built only while logging is on (a body copy per request otherwise).
		if (!DiagnosticLog.Enabled)
		{
			return;
		}

		string preview =
			body is null
				? "-"
				: body.Length <= Limit
					? body
					: body[..Limit] + $"... (+{body.Length - Limit} chars)";

		DiagnosticLog.Write($"[SCHUTZENGEL] {method.Method} {path} {preview}");
	}

	private static void Log(string message) =>
		DiagnosticLog.Write($"[SCHUTZENGEL] {message}");

	private static HttpRequestMessage CreateRequest(HttpMethod method, string path)
	{
		var request = new HttpRequestMessage(method, new Uri(new Uri(BaseUrl), path));

		request.Headers.TryAddWithoutValidation("Accept", "*/*");
		request.Headers.TryAddWithoutValidation("Accept-Language", "en,en-US;q=0.9,de;q=0.8,de-DE;q=0.7,sq;q=0.6");
		request.Headers.TryAddWithoutValidation("DNT", "1");
		request.Headers.TryAddWithoutValidation("Origin", "https://m.dvb.de");
		request.Headers.TryAddWithoutValidation("Referer", "https://m.dvb.de/");
		request.Headers.TryAddWithoutValidation("Sec-Fetch-Dest", "empty");
		request.Headers.TryAddWithoutValidation("Sec-Fetch-Mode", "cors");
		request.Headers.TryAddWithoutValidation("Sec-Fetch-Site", "same-origin");
		request.Headers.TryAddWithoutValidation("User-Agent", BrowserUserAgent);
		request.Headers.TryAddWithoutValidation("sec-ch-ua", "\"Not:A-Brand\";v=\"8\", \"Chromium\";v=\"156\", \"Microsoft Edge\";v=\"156\"");
		request.Headers.TryAddWithoutValidation("sec-ch-ua-mobile", "?0");
		request.Headers.TryAddWithoutValidation("sec-ch-ua-platform", "\"Windows\"");

		return request;
	}
}
