using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Text;
using DDjourneys.Core.Diagnostics;

namespace DDjourneys.Core.Api;

/// <summary>Small HTTP client with bounded retries for idempotent GET requests.</summary>
public sealed class ApiClient : IDisposable
{
	private readonly HttpClient _httpClient;
	private readonly bool _ownsClient;
	private const int MaxRetries = 3;

	/// <summary>
	/// The app's "request timeout" setting: the budget of every call that names none (5..60 s). The HttpClient itself has
	/// no timeout: it would cap every longer per-call budget.
	/// </summary>
	public static TimeSpan DefaultTimeout
	{
		get;
		set => field = TimeLimit(value.TotalSeconds);
	} = TimeSpan.FromSeconds(15);

	/// <summary>A time limit in seconds as a budget, kept within 5..60 s.</summary>
	public static TimeSpan TimeLimit(double seconds) => TimeSpan.FromSeconds(Math.Clamp(seconds, 5, 60));

	public ApiClient()
	{
		_httpClient = CreateHttpClient();
		_ownsClient = true;
	}

	public ApiClient(HttpClient httpClient)
	{
		_httpClient = httpClient;
	}

	/// <summary>Sends a GET request with bounded retries for transient failures.</summary>
	public async Task<string> GetAsync(string requestUri, TimeSpan? timeout = null,
		CancellationToken cancellationToken = default)
	{
		TimeSpan budget = timeout ?? DefaultTimeout;
		long begun = Stopwatch.GetTimestamp();

		using var timeoutCts = new CancellationTokenSource(budget);

		using var linkedCts =
			CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);

		CancellationToken requestToken = linkedCts.Token;

		// The wait before the next attempt; null when there is none, or when the wait does not fit into what is left of the
		// time: the failure counts at once then, with its reason.
		TimeSpan? Pause(int attempt, TimeSpan? retryAfter) =>
			attempt < MaxRetries && RetryDelay(retryAfter, attempt) is var delay && delay < budget - Stopwatch.GetElapsedTime(begun)
				? delay
				: null;

		try
		{
			for (int attempt = 1; ; attempt++)
			{
				long started = Stopwatch.GetTimestamp();
				TimeSpan? pause = null;

				try
				{
					using HttpResponseMessage response =
						await _httpClient.GetAsync(requestUri, requestToken).ConfigureAwait(false);

					string content = await response.Content.ReadAsStringAsync(requestToken).ConfigureAwait(false);

					LogExchange("GET", requestUri, null, response, content, started, attempt);

					if (IsTransient((int)response.StatusCode)) pause = Pause(attempt, ReadRetryAfter(response));

					if (pause is null)
					{
						EnsureSuccess(response, content);

						return content;
					}
				}
				catch (Exception ex) when (ex is HttpRequestException or IOException && (pause = Pause(attempt, null)) is not null)
				{
					DiagnosticLog.Write($"[HTTP] GET {requestUri} network failure, retry {attempt}: {ex.GetBaseException().Message}");
				}

				await Task.Delay(pause.Value, requestToken).ConfigureAwait(false);
			}
		}
		catch (Exception ex) when (IsUnreachable(ex, cancellationToken))
		{
			throw new ApiException(string.Empty, null, true, null, ex);
		}
	}

	/// <summary>
	/// Opens a pooled connection to <paramref name="origin"/> (name lookup, TCP, TLS) ahead of the first real
	/// request, which then skips those round trips. A HEAD whose answer does not matter; every failure is
	/// ignored, and the caller asks only while a network is there (no exception on an offline start).
	/// </summary>
	public async Task WarmUpAsync(string origin, CancellationToken cancellationToken = default)
	{
		using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

		timeoutCts.CancelAfter(TimeSpan.FromSeconds(5));

		long started = Stopwatch.GetTimestamp();

		try
		{
			using var request = new HttpRequestMessage(HttpMethod.Head, origin);

			using HttpResponseMessage response = await _httpClient.SendAsync(request,
				HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token).ConfigureAwait(false);

			DiagnosticLog.Write(
				$"[HTTP] warm-up {origin} -> {(int)response.StatusCode} in {Stopwatch.GetElapsedTime(started).TotalMilliseconds:0} ms");
		}
		catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException)
		{
			DiagnosticLog.Write($"[HTTP] warm-up {origin} failed: {ex.GetBaseException().Message}");
		}
	}

	// Answers of files the server marks with a validator (ETag, Last-Modified), by address: asked again, they cost 0 bytes
	// while unchanged (304). Only for whole files fetched by GetRevalidatedAsync.
	private readonly ConcurrentDictionary<string, (string? ETag, DateTimeOffset? Modified, string Body)> _validated = new(StringComparer.Ordinal);

	/// <summary>
	/// A GET of a whole file that the server can confirm as unchanged: the second ask sends the validators of the first
	/// answer and takes the kept body on 304 (the VVO P+R file: 195 KB, never compressed). No retries.
	/// </summary>
	public async Task<string> GetRevalidatedAsync(string requestUri, TimeSpan? timeout = null,
		CancellationToken cancellationToken = default)
	{
		try
		{
			using var timeoutCts = new CancellationTokenSource(timeout ?? DefaultTimeout);
			using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);
			using var request = new HttpRequestMessage(HttpMethod.Get, requestUri);

			bool known = _validated.TryGetValue(requestUri, out (string? ETag, DateTimeOffset? Modified, string Body) kept);

			if (known && kept.ETag is { } etag) request.Headers.TryAddWithoutValidation("If-None-Match", etag);
			if (known && kept.Modified is { } modified) request.Headers.IfModifiedSince = modified;

			long started = Stopwatch.GetTimestamp();

			using HttpResponseMessage response =
				await _httpClient.SendAsync(request, linkedCts.Token).ConfigureAwait(false);

			if (known && response.StatusCode == HttpStatusCode.NotModified)
			{
				DiagnosticLog.Write($"[HTTP] GET {requestUri} -> 304 unchanged in {Stopwatch.GetElapsedTime(started).TotalMilliseconds:0} ms");

				return kept.Body;
			}

			string content = await response.Content.ReadAsStringAsync(linkedCts.Token).ConfigureAwait(false);

			LogExchange("GET", requestUri, null, response, content, started, 1);
			EnsureSuccess(response, content);

			string? tag = response.Headers.ETag?.ToString();
			DateTimeOffset? lastModified = response.Content.Headers.LastModified;

			if (tag is not null || lastModified is not null)
			{
				_validated[requestUri] = (tag, lastModified, content);
			}

			return content;
		}
		catch (Exception ex) when (IsUnreachable(ex, cancellationToken))
		{
			throw new ApiException(string.Empty, null, true, null, ex);
		}
	}

	/// <summary>
	/// Sends a JSON POST once. A dropped response does not prove the server did not process
	/// the request, so replaying it could create duplicate work at the provider.
	/// </summary>
	public Task<string> PostJsonAsync(string requestUri, string json, TimeSpan? timeout = null,
		CancellationToken cancellationToken = default) =>
		PostAsync(requestUri, json, "application/json", timeout, cancellationToken);

	/// <summary>Sends an XML POST once (same rules as <see cref="PostJsonAsync"/>).</summary>
	public Task<string> PostXmlAsync(string requestUri, string xml, TimeSpan? timeout = null,
		CancellationToken cancellationToken = default) =>
		PostAsync(requestUri, xml, "text/xml", timeout, cancellationToken);

	/// <summary>
	/// Downloads a binary resource once (no retries) and returns its bytes and media type.
	/// Non-success statuses throw <see cref="ApiException"/> like the other calls.
	/// </summary>
	public async Task<(byte[] Content, string? MediaType)> GetBytesAsync(string requestUri, string accept,
		TimeSpan? timeout = null, CancellationToken cancellationToken = default)
	{
		try
		{
			using var timeoutCts = new CancellationTokenSource(timeout ?? DefaultTimeout);

			using var linkedCts =
				CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);

			CancellationToken requestToken = linkedCts.Token;

			using var request = new HttpRequestMessage(HttpMethod.Get, requestUri);

			request.Headers.Accept.ParseAdd(accept);

			using HttpResponseMessage response =
				await _httpClient.SendAsync(request, requestToken).ConfigureAwait(false);

			byte[] bytes = await response.Content.ReadAsByteArrayAsync(requestToken).ConfigureAwait(false);

			DiagnosticLog.Write(
				$"[HTTP] GET {requestUri} -> {(int)response.StatusCode} {response.Content.Headers.ContentType?.MediaType} {bytes.Length} bytes");

			if (!response.IsSuccessStatusCode)
			{
				EnsureSuccess(response, Encoding.UTF8.GetString(bytes));
			}

			return (bytes, response.Content.Headers.ContentType?.MediaType);
		}
		catch (Exception ex) when (IsUnreachable(ex, cancellationToken))
		{
			throw new ApiException(string.Empty, null, true, null, ex);
		}
	}

	private async Task<string> PostAsync(string requestUri, string body, string mediaType, TimeSpan? timeout,
		CancellationToken cancellationToken)
	{
		try
		{
			using var timeoutCts = new CancellationTokenSource(timeout ?? DefaultTimeout);

			using var linkedCts =
				CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);

			CancellationToken requestToken = linkedCts.Token;

			using var content = new StringContent(body, Encoding.UTF8, mediaType);

			long started = Stopwatch.GetTimestamp();

			using HttpResponseMessage response =
				await _httpClient.PostAsync(requestUri, content, requestToken).ConfigureAwait(false);

			string responseContent =
				await response.Content.ReadAsStringAsync(requestToken).ConfigureAwait(false);

			LogExchange("POST", requestUri, body, response, responseContent, started, 1);

			EnsureSuccess(response, responseContent);

			return responseContent;
		}
		catch (Exception ex) when (IsUnreachable(ex, cancellationToken))
		{
			throw new ApiException(string.Empty, null, true, null, ex);
		}
	}

	/// <summary>
	/// A failure that means the service could not be reached: no connection (<see cref="HttpRequestException"/>),
	/// a connection that broke while the body was read (<c>HttpIOException</c>, an <see cref="IOException"/>), or the
	/// call's own time budget (a cancellation the caller did not ask for). Thrown on as an <see cref="ApiException"/>
	/// without a message (callers show localized text); the cause stays for logs.
	/// </summary>
	private static bool IsUnreachable(Exception ex, CancellationToken cancellationToken) =>
		ex is HttpRequestException or IOException
		|| (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested);

	private static void LogExchange(string method, string requestUri, string? requestBody,
		HttpResponseMessage response, string responseBody, long started, int attempt)
	{
		if (!DiagnosticLog.Enabled) return;

		DiagnosticLog.Write(
			$"[HTTP] {method} {requestUri} attempt {attempt} -> {(int)response.StatusCode} in {Stopwatch.GetElapsedTime(started).TotalMilliseconds:0} ms");

		if (requestBody is not null)
		{
			DiagnosticLog.Api("HTTP", "request body:", requestBody);
		}

		DiagnosticLog.Api("HTTP", "response body:", responseBody);
	}

	private static TimeSpan RetryDelay(TimeSpan? retryAfter, int attempt)
	{
		TimeSpan delay = retryAfter ?? attempt switch { 1 => TimeSpan.FromMilliseconds(500), 2 => TimeSpan.FromSeconds(2), _ => TimeSpan.FromSeconds(4) };

		return delay < TimeSpan.Zero ? TimeSpan.Zero : delay;
	}

	private static void EnsureSuccess(HttpResponseMessage response, string responseBody)
	{
		if (response.IsSuccessStatusCode) return;

		int statusCode = (int)response.StatusCode;

		throw ApiException.FromResponse(statusCode, response.ReasonPhrase, responseBody,
			IsTransient(statusCode), ReadRetryAfter(response));
	}

	private static bool IsTransient(int statusCode) =>
		statusCode is 408 or 425 or 429 or 500 or 502 or 503 or 504;

	/// <summary>Retry-After comes either as seconds or as an absolute date.</summary>
	private static TimeSpan? ReadRetryAfter(HttpResponseMessage response)
	{
		if (response.Headers.RetryAfter is not { } header) return null;

		if (header.Delta is { } delta) return delta;

		return header.Date is { } date ? date - DateTimeOffset.UtcNow : null;
	}

	/// <summary>The system's own HTTP client where the app must use that one (iPhone and iPad); set before the first request.</summary>
	public static Func<HttpMessageHandler>? SystemHandler { get; set; }

	/// <summary>
	/// The handler every client of the app uses: compressed answers (the trip lists are large JSON that packs to a
	/// fifth), pooled connections that are renewed now and then (DNS changes, mobile networks) and dropped when idle.
	/// </summary>
	public static HttpMessageHandler CreateHandler() =>
		SystemHandler?.Invoke() ?? new SocketsHttpHandler
		{
			AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli,
			PooledConnectionLifetime = TimeSpan.FromMinutes(5),
			// The VVO WebAPI drops a connection after 60 s idle (measured): closing it first means a request never
			// meets a connection the server is just tearing down.
			PooledConnectionIdleTimeout = TimeSpan.FromSeconds(45)
		};

	/// <summary>The app's name and where to find it, for every service it asks (map services want to know); never anything about the user.</summary>
	public const string UserAgent = "DDjourneys (+https://github.com/Scharkenberg/DDjourneys)";

	private static HttpClient CreateHttpClient()
	{
		var client =
			new HttpClient(CreateHandler(), disposeHandler: true) { Timeout = Timeout.InfiniteTimeSpan };

		client.DefaultRequestHeaders.Accept.ParseAdd("application/json");

		client.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);

		return client;
	}

	public void Dispose()
	{
		if (_ownsClient) _httpClient.Dispose();
	}
}