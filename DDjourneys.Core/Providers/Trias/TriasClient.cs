using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.ExceptionServices;
using System.Xml;
using System.Xml.Linq;
using DDjourneys.Core.Diagnostics;
using DDjourneys.Core.Api;
using DDjourneys.Core.Storage;

namespace DDjourneys.Core.Providers.Trias;

/// <summary>
/// Posts TRIAS requests, one XML document each.
/// </summary>
/// <remarks>
/// Every request is written for TRIAS 1.4 first. When the server rejects it (HTTP error, unreadable answer or
/// a TRIAS error message without any result) it is written again for 1.3, then 1.2, then 1.1. The version
/// that worked is remembered per kind of request, and 1.4 is tried again after <see cref="Reprobe"/>.
/// Unreachable servers and timeouts never trigger a downgrade: a different version cannot fix them.
/// Only a version that brought results is remembered: the VVO's server answers an empty board in 1.2 with an
/// internal error (-100) and names it (-4030) only in 1.1, which must not become the version for all boards.
/// The versions are kept across starts (<see cref="StoreKey"/>): the VVO's server refuses 1.4 and 1.3 with an
/// HTTP error, so without it the first request of each kind paid two rejected round trips on every start.
/// </remarks>
public sealed class TriasClient
{
	private const string Endpoint = InterfaceSchemas.TriasUrl;

	private static readonly TimeSpan Reprobe = TimeSpan.FromDays(1);

	/// <summary>Preference with the working versions: <c>Kind=minor@unix seconds</c>, separated by ';'.</summary>
	public const string StoreKey = "trias.versions";

	private static readonly string[] ResultElements =
	[
		"TripResult",
		"StopEventResult",
		"LocationResult",
		"TripInfoResult"];

	private readonly ApiClient _apiClient;
	private readonly ConcurrentDictionary<TriasRequestKind, (int Minor, DateTimeOffset Since)> _working = new();
	private readonly IKeyValueStore? _store;

	public TriasClient(ApiClient apiClient, IKeyValueStore? store = null)
	{
		_apiClient = apiClient;
		_store = store;

		Load();
	}

	private void Load()
	{
		try
		{
			foreach (string entry in (_store?.Get(StoreKey) ?? string.Empty).Split(';', StringSplitOptions.RemoveEmptyEntries))
			{
				string[] parts = entry.Split('=', '@');

				if (parts.Length == 3
					&& Enum.TryParse(parts[0], out TriasRequestKind kind)
					&& int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out int minor)
					&& minor >= TriasDialect.Oldest.Minor
					&& minor < TriasDialect.Latest.Minor
					&& long.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out long seconds))
				{
					_working[kind] = (minor, DateTimeOffset.FromUnixTimeSeconds(seconds));
				}
			}
		}
		catch (Exception ex) { DiagnosticLog.Write($"[TRIAS] stored versions unreadable: {ex.Message}"); }
	}

	private void Save()
	{
		try
		{
			_store?.Set(
				StoreKey,
				string.Join(
					';',
					_working.Select(pair => string.Create(CultureInfo.InvariantCulture, $"{pair.Key}={pair.Value.Minor}@{pair.Value.Since.ToUnixTimeSeconds()}"))));
		}
		catch (Exception ex) { DiagnosticLog.Write($"[TRIAS] storing the versions failed: {ex.Message}"); }
	}

	/// <summary>The version a kind of request currently uses (1.4 until a downgrade was needed).</summary>
	internal TriasDialect Current(TriasRequestKind kind)
	{
		if (_working.TryGetValue(kind, out (int Minor, DateTimeOffset Since) known)
			&& DateTimeOffset.UtcNow - known.Since < Reprobe)
		{
			return new TriasDialect(known.Minor);
		}

		return TriasDialect.Latest;
	}

	internal async Task<XDocument> SendAsync(TriasRequestKind kind, Func<TriasDialect, XDocument> build,
		CancellationToken cancellationToken, TimeSpan? timeout = null)
	{
		TriasDialect? next = Current(kind);
		XDocument? rejected = null;
		Exception? failure = null;

		while (next is { } dialect)
		{
			string outcome;

			try
			{
				XDocument response =
					await PostAsync(build(dialect), timeout, cancellationToken).ConfigureAwait(false);

				bool results = ResultElements.Any(name => response.Deep(name).Any());

				if (results | IsAccepted(response, out string? reason))
				{
					if (results) Remember(kind, dialect);

					DiagnosticLog.Write($"[TRIAS] {kind}: version {dialect.Version} accepted{(results ? string.Empty : ", nothing found")}");

					return response;
				}

				rejected = response;
				failure = null;
				outcome = reason ?? "error message";
			}
			catch (ApiException ex) when (!ex.IsTransient)
			{
				failure = ex;
				outcome = "HTTP " + (ex.StatusCode?.ToString() ?? "error");
			}
			catch (InvalidOperationException ex)
			{
				failure = ex;
				outcome = "unreadable response";
			}

			next = dialect.Older;

			DiagnosticLog.Write(
				next is { } older
					? $"[TRIAS] {kind}: version {dialect.Version} rejected ({outcome}), falling back to {older.Version}"
					: $"[TRIAS] {kind}: version {dialect.Version} rejected ({outcome}), no older version left");
		}

		if (rejected is not null)
		{
			// The caller reads the TRIAS error from the last answer.
			return rejected;
		}

		ExceptionDispatchInfo.Capture(failure ?? new TriasUnreadableException()).Throw();

		return null!;
	}

	private void Remember(TriasRequestKind kind, TriasDialect dialect)
	{
		if (dialect.Minor == TriasDialect.Latest.Minor)
		{
			if (_working.TryRemove(kind, out _))
			{
				Save();
			}

			return;
		}

		(int Minor, DateTimeOffset Since)? before =
			_working.TryGetValue(kind, out (int Minor, DateTimeOffset Since) was) ? was : null;

		// Keep the moment of the downgrade: a success on the same version must not push the re-probe of 1.4 out
		// (after a re-probe failed again, the clock starts anew).
		_working.AddOrUpdate(
			kind,
			(dialect.Minor, DateTimeOffset.UtcNow),
			(_, known) => known.Minor == dialect.Minor && DateTimeOffset.UtcNow - known.Since < Reprobe
				? known
				: (dialect.Minor, DateTimeOffset.UtcNow));

		// Written only when the remembered version or its moment changed: not on every request.
		if (_working.TryGetValue(kind, out (int Minor, DateTimeOffset Since) now) && now != before)
		{
			Save();
		}
	}

	/// <summary>
	/// An answer without a result is accepted when it reports no error, or one about what was asked. Anything else is
	/// taken as the server not understanding the request.
	/// </summary>
	private static bool IsAccepted(XDocument response, out string? reason)
	{
		reason = null;

		if (TriasMapper.Error(response) is not { } error) return true;

		if (TriasMapper.IsUnderstood(error.Code)) return true;

		reason = $"{error.Code}: {error.Text}";

		return false;
	}

	private async Task<XDocument> PostAsync(XDocument request, TimeSpan? timeout,
		CancellationToken cancellationToken)
	{
		string response =
			await _apiClient
				.PostXmlAsync(Endpoint, request.Declaration + Environment.NewLine + request.Root, timeout,
					cancellationToken).ConfigureAwait(false);

		try
		{
			return XDocument.Parse(response);
		}
		catch (XmlException ex)
		{
			throw new TriasUnreadableException(ex);
		}
	}
}

/// <summary>
/// The TRIAS server answered with something that is no TRIAS document (a maintenance page, a cut-off body). It stays an
/// <see cref="InvalidOperationException"/> (the version step-down and the provider's results catch that type), and has a
/// type of its own so a page can word it as the unreachable service it is.
/// </summary>
public sealed class TriasUnreadableException(Exception? innerException = null)
	: InvalidOperationException("trias_unreadable_response", innerException);
