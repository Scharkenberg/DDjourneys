using System.Diagnostics;
using DDjourneys.Core.Diagnostics;

namespace DDjourneys.Core.Api;

/// <summary>Small HTTP client with bounded retries for idempotent GET requests.</summary>
public sealed class ApiClient : IDisposable
{
	private readonly HttpClient _httpClient;
	private readonly bool _ownsClient;
	private const int MaxRetries = 3;

	/// <summary>
	/// Budget used when the caller passes none. The HttpClient itself has no timeout of its own,
	/// otherwise it would cap every per-call timeout longer than its fixed value.
	/// </summary>

	/// <summary>The app's "request timeout" setting: the budget of every call that names none (5..60 s).</summary>
	public static TimeSpan DefaultTimeout
	{
		get;
		set => field = TimeSpan.FromSeconds(Math.Clamp(value.TotalSeconds, 5, 60));
	} = TimeSpan.FromSeconds(15);

	public ApiClient()
	{
		_httpClient = CreateHttpClient();
		_ownsClient = true;
	}

	public ApiClient(HttpClient httpClient)
	{
		_httpClient = httpClient;
		_ownsClient = false;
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

		// A wait that does not fit into what is left of the time is not begun: the failure counts at once, with its reason.
		bool Retries(int attempt, TimeSpan? retryAfter) =>
			attempt < MaxRetries && RetryDelay(retryAfter, attempt) < budget - Stopwatch.GetElapsedTime(begun);

		for (int attempt = 1; ; attempt++)
		{
			long started = Stopwatch.GetTimestamp();

			try
			{
				using HttpResponseMessage response =
					await _httpClient.GetAsync(requestUri, requestToken).ConfigureAwait(false);

				string content = await response.Content.ReadAsStringAsync(requestToken).ConfigureAwait(false);

				LogExchange("GET", requestUri, null, response, content, started, attempt);

				// A transient status is retried as an answer, not thrown and caught (one first-chance exception per
				// retry); the last attempt throws through EnsureSuccess like every other failure.
				if (!response.IsSuccessStatusCode
					&& IsTransient((int)response.StatusCode)
					&& Retries(attempt, ReadRetryAfter(response)))
				{
					DiagnosticLog.Write($"[HTTP] GET {requestUri} transient status {(int)response.StatusCode}, retry {attempt}");

					await DelayRetryAsync(ReadRetryAfter(response), attempt, cancellationToken, requestToken)
						.ConfigureAwait(false);

					continue;
				}

				EnsureSuccess(response, content);

				return content;
			}
			catch (ApiException ex)
				when (ex.IsTransient && Retries(attempt, ex.RetryAfter))
			{
				DiagnosticLog.Write($"[HTTP] GET {requestUri} transient failure, retry {attempt}: {ex.Message}");

				await DelayRetryAsync(ex.RetryAfter, attempt, cancellationToken, requestToken)
					.ConfigureAwait(false);
			}
			catch (Exception ex)
				when (ex is HttpRequestException or IOException && Retries(attempt, null))
			{
				// IOException: the connection broke while the BODY was read (HttpIOException), which is not an
				// HttpRequestException.
				DiagnosticLog.Write($"[HTTP] GET {requestUri} network failure, retry {attempt}: {ex.Message}");

				await DelayRetryAsync(null, attempt, cancellationToken, requestToken).ConfigureAwait(false);
			}
			catch (Exception ex) when (IsUnreachable(ex, cancellationToken))
			{
				// A network failure or our own time budget ran out. No message (callers show localized text), the cause stays for logs.
				throw new ApiException(string.Empty, null, true, null, ex);
			}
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
			DiagnosticLog.Write($"[HTTP] warm-up {origin} failed: {ex.Message}");
		}
	}

	// Answers of files the server marks with a validator (ETag, Last-Modified), by address: asked again, they cost 0 bytes
	// while unchanged (304). Only for whole files fetched by GetRevalidatedAsync.
	private readonly System.Collections.Concurrent.ConcurrentDictionary<string, (string? ETag, DateTimeOffset? Modified, string Body)> _validated = new(StringComparer.Ordinal);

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

			if (known && response.StatusCode == System.Net.HttpStatusCode.NotModified)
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
		catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
		{
			throw new ApiException(string.Empty, null, true, null, ex);
		}
		catch (Exception ex) when (ex is HttpRequestException or IOException)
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
		TimeSpan? timeout = null, string? userAgent = null, CancellationToken cancellationToken = default)
	{
		try
		{
			using var timeoutCts = new CancellationTokenSource(timeout ?? DefaultTimeout);

			using var linkedCts =
				CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);

			CancellationToken requestToken = linkedCts.Token;

			using var request = new HttpRequestMessage(HttpMethod.Get, requestUri);

			request.Headers.Accept.ParseAdd(accept);

			// A service that asks its clients to say who they are (tile servers) gets the app's own name
			// instead of the client's default.
			if (userAgent is { Length: > 0 })
			{
				request.Headers.UserAgent.ParseAdd(userAgent);
			}

			using HttpResponseMessage response =
				await _httpClient.SendAsync(request, requestToken).ConfigureAwait(false);

			byte[] bytes = await response.Content.ReadAsByteArrayAsync(requestToken).ConfigureAwait(false);

			DiagnosticLog.Write(
				$"[HTTP] GET {requestUri} -> {(int)response.StatusCode} {response.Content.Headers.ContentType?.MediaType} {bytes.Length} bytes");

			if (!response.IsSuccessStatusCode)
			{
				EnsureSuccess(response, System.Text.Encoding.UTF8.GetString(bytes));
			}

			return (bytes, response.Content.Headers.ContentType?.MediaType);
		}
		catch (Exception ex) when (IsUnreachable(ex, cancellationToken))
		{
			// A network failure or our own time budget ran out. No message (callers show localized text), the cause stays for logs.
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

			using var content = new StringContent(body, System.Text.Encoding.UTF8, mediaType);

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
			// A network failure or our own time budget ran out. No message (callers show localized text), the cause stays for logs.
			throw new ApiException(string.Empty, null, true, null, ex);
		}
	}

	/// <summary>
	/// A failure that means the service could not be reached: no connection (<see cref="HttpRequestException"/>),
	/// a connection that broke while the body was read (<c>HttpIOException</c>, an <see cref="IOException"/>), or the
	/// call's own time budget (a cancellation the caller did not ask for).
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

	private static async Task DelayRetryAsync(TimeSpan? retryAfter, int attempt,
		CancellationToken callerToken, CancellationToken cancellationToken)
	{
		try
		{
			await Task.Delay(RetryDelay(retryAfter, attempt), cancellationToken).ConfigureAwait(false);
		}
		catch (OperationCanceledException ex)
			when (!callerToken.IsCancellationRequested)
		{
			// The time budget ran out during the back-off: a failure, not the caller's cancellation
			// (thrown from a catch clause, so GetAsync's own conversion would not see it).
			throw new ApiException(string.Empty, null, true, null, ex);
		}
	}

	private static void EnsureSuccess(HttpResponseMessage response, string responseBody)
	{
		if (response.IsSuccessStatusCode) return;

		int statusCode = (int)response.StatusCode;

		throw ApiException.FromResponse(statusCode, response.ReasonPhrase, responseBody,
			IsTransient(statusCode), ReadRetryAfter(response));
	}

	private static bool IsTransient(int statusCode) =>
		statusCode is
			408 or
			425 or
			429 or
			500 or
			502 or
			503 or
			504;

	/// <summary>Retry-After comes either as seconds or as an absolute date.</summary>
	private static TimeSpan? ReadRetryAfter(HttpResponseMessage response)
	{
		if (response.Headers.RetryAfter is not { } header) return null;

		if (header.Delta is { } delta) return delta;

		return header.Date is { } date ? date - DateTimeOffset.UtcNow : null;
	}

	/// <summary>
	/// The handler every client of the app uses: compressed answers (the trip lists are large JSON that packs to a
	/// fifth), pooled connections that are renewed now and then (DNS changes, mobile networks) and dropped when idle.
	/// </summary>
	public static SocketsHttpHandler CreateHandler() =>
		new()
		{
			AutomaticDecompression =
				System.Net.DecompressionMethods.GZip
				| System.Net.DecompressionMethods.Deflate
				| System.Net.DecompressionMethods.Brotli,
			PooledConnectionLifetime = TimeSpan.FromMinutes(5),
			// The VVO WebAPI drops a connection after 60 s idle (measured): closing it first means a request never
			// meets a connection the server is just tearing down.
			PooledConnectionIdleTimeout = TimeSpan.FromSeconds(45)
		};

	private static HttpClient CreateHttpClient()
	{
		var client =
			new HttpClient(CreateHandler(), disposeHandler: true) { Timeout = Timeout.InfiniteTimeSpan };

		client.DefaultRequestHeaders.Accept.ParseAdd("application/json");

		client.DefaultRequestHeaders.UserAgent.ParseAdd("curl/8.22.0");

		return client;
	}

	public void Dispose()
	{
		if (_ownsClient)
		{
			_httpClient.Dispose();
		}
	}
}