using System.Runtime.CompilerServices;
using DDjourneys.Core.Api;
using DDjourneys.Core.Diagnostics;
using DDjourneys.Core.Models;
using DDjourneys.Core.Providers.Abstractions;
using DDjourneys.Core.Providers.Vvo.Mapping;
using DDjourneys.Core.Providers.Vvo.Models;
using DDjourneys.Core.Providers.Vvo.Requests;
using DDjourneys.Core.Services;

namespace DDjourneys.Core.Providers.Vvo;

/// <summary>Provides journey planning using the VVO WebAPI.</summary>
public sealed class VvoJourneyProvider(VvoApiClient apiClient) :
	IJourneyProvider,
	IJourneyContinuationProvider,
	IJourneyExtrasProvider,
	IProviderDescriptor
{
	private const int MaxContinuationResults = 10;

	/// <inheritdoc />
	public int MostAdjacent => MaxContinuationResults;

	/// <inheritdoc />
	public ProviderInfo Info => VvoProviderInfo.Value;

	/// <inheritdoc />
	public async Task<JourneyResult> SearchAsync(JourneyQuery query,
		CancellationToken cancellationToken = default)
	{
		if (CheckEndpoints(query.From, query.To, query.Via) is { } unsuitable) return unsuitable;

		Location? viaStop = await ResolveViaStopAsync(query, cancellationToken).ConfigureAwait(false);
		if (query.Via is not null && viaStop is null)
		{
			return JourneyResult.NotSuitable("vvo_via_stop_unavailable");
		}

		var request =
			new VvoTripRequest
			{
				Origin = query.From.Id ?? string.Empty,
				Destination = query.To.Id ?? string.Empty,
				Time = query.DateTime,
				IsArrivalTime = query.SearchMode == JourneySearchMode.Arrival,
				ShortTermChanges = true,
				Via = viaStop?.Id,
				StandardSettings = CreateStandardSettings(query.Routing, query.Via is not null),
				MobilitySettings = CreateMobilitySettings(query.Routing)
			};

		return await TripsAsync(query, timeout => apiClient.GetTripsAsync(request, timeout, cancellationToken), "journey request")
			.ConfigureAwait(false);
	}

	private async Task<Location?> ResolveViaStopAsync(JourneyQuery query, CancellationToken cancellationToken)
	{
		if (query.Via is not { } via) return null;

		if (via.IsStation) return via;

		if (via.Latitude is not { } latitude || via.Longitude is not { } longitude
			|| !VvoCoordinateConverter.TryToGk4(latitude, longitude, out (double Easting, double Northing) gk4))
		{
			return null;
		}

		try
		{
			VvoPointResponse? points = await apiClient.FindPointsByCoordinatesAsync(
				gk4.Easting, gk4.Northing,
				ApiClient.TimeLimit(query.TimeoutSeconds),
				cancellationToken).ConfigureAwait(false);

			return points?.Points
				.Where(point => point.IsStop)
				.Select(VvoLocationProvider.Map).FirstOrDefault();
		}
		catch (Exception ex) when (ex is not OperationCanceledException)
		{
			DiagnosticLog.Write($"VVO via stop lookup failed: {ex.Message}");

			return null;
		}
	}

	/// <summary>The route the journey came from, when asking again found nothing: better than telling the person the trip is gone.</summary>
	private static (VvoRoute Route, string? SessionId, VvoStatus? Status)? Stale(
		(VvoRoute Route, string? SessionId, VvoStatus? Status)? remembered,
		string reason)
	{
		if (remembered is not null)
		{
			DiagnosticLog.Write($"[VVO SCHUTZENGEL] {reason}: following with the route the journey was found with");
		}

		return remembered;
	}

	/// <summary>How long the route a search returned stays good for following it without asking VVO again.</summary>
	private static readonly TimeSpan RememberedConnectionAge = TimeSpan.FromMinutes(10);

	/// <summary>
	/// The VVO's own route of a journey, which the Schutzengel service takes as raw data. The mapper remembers it for the
	/// journeys of this process; any other (a restart, a spliced journey) is found by asking the VVO again.
	/// </summary>
	public async Task<
		(VvoRoute Route, string? SessionId, VvoStatus? Status)?>
		GetSchutzengelConnectionAsync(Journey target, CancellationToken cancellationToken = default)
	{
		if (string.IsNullOrWhiteSpace(target.From.Id) || string.IsNullOrWhiteSpace(target.To.Id)) return null;

		// Only a recent one: an old search's session and real-time state are not what a new follow should hand over.
		(VvoRoute Route, string? SessionId, VvoStatus? Status)? stale = null;

		if (VvoJourneyMapper.TryGetConnection(target, out VvoJourneyMapper.VvoConnection? remembered))
		{
			if (DateTimeOffset.UtcNow - remembered.MappedAt < RememberedConnectionAge)
			{
				return (remembered.Route, remembered.SessionId, remembered.Status);
			}

			// Older than that: ask again, but when the service no longer lists it in an ordinary search (a journey
			// through a stop-over is not in one), the route the journey came from is still the best there is.
			stale = (remembered.Route, remembered.SessionId, remembered.Status);
		}

		// The planned time: a delayed journey's expected one may lie after the planned connection.
		DateTimeOffset requestedTime = JourneyWindow.PlannedStart(target) ?? target.Departure ?? DateTimeOffset.UtcNow;

		var request =
			new VvoTripRequest
			{
				Origin = target.From.Id,
				Destination = target.To.Id,
				Time = requestedTime,
				IsArrivalTime = false,
				ShortTermChanges = true,
				StandardSettings = CreateStandardSettings(RoutingOf(target)),
				MobilitySettings = CreateMobilitySettings(RoutingOf(target))
			};

		VvoTripResponse? response =
			await apiClient.GetTripsAsync(request, TimeSpan.FromSeconds(15), cancellationToken)
			.ConfigureAwait(false);

		if (response is null || response.Routes.Count == 0) return Stale(stale, "the service lists no route");

		IReadOnlyList<Journey> journeys = VvoJourneyMapper.Map(response,
			target.Origin?.ToLocation(), target.Destination?.ToLocation());

		List<(Journey Journey, int Score, double TimeDeltaSeconds)> candidates = [];

		// Strict first (same stops); then lenient (same legs and times, stops may have changed in real time).
		for (int pass = 0; pass < 2 && candidates.Count == 0; pass++)
		{
			bool strict = pass == 0;

			foreach (Journey candidate in journeys)
			{
				int score = GetTrackingMatchScore(target, candidate, strict);

				double delta = GetScheduledTimeDeltaSeconds(target, candidate);

				if (score <= 0 || (!strict && delta > 300 * Math.Max(1, target.Legs.Count))) continue;

				candidates.Add((candidate, score, delta));
			}
		}

		if (candidates.Count == 0)
		{
			DiagnosticLog.Write(
				$"[VVO SCHUTZENGEL] No match among {journeys.Count} routes for {target.From.Id}->{target.To.Id} at {requestedTime:u} (legs={target.Legs.Count}).");

			return Stale(stale, "no route matches");
		}

		(Journey journey, int bestScore, double bestDelta) =
			candidates.OrderByDescending(item => item.Score).ThenBy(item => item.TimeDeltaSeconds).First();

		if (!VvoJourneyMapper.TryGetConnection(journey, out VvoJourneyMapper.VvoConnection? matched))
		{
			return Stale(stale, "the matched route has no remembered connection");
		}

		DiagnosticLog.Write($"[VVO SCHUTZENGEL] matched route {matched.Route.RouteId}, score {bestScore}, {bestDelta:F0} s apart, session {response.SessionId}");

		return (matched.Route, response.SessionId, response.Status);
	}

	/// <inheritdoc />
	public async Task<JourneyResult> GetAdjacentAsync(JourneyQuery query, Journey currentJourney, bool previous,
		int count, CancellationToken cancellationToken = default)
	{
		if (CheckEndpoints(query.From, query.To,
			query.Via is { IsStation: false } ? null : query.Via) is { } unsuitable)
		{
			return unsuitable;
		}

		// The session id of the original search is the only way to continue it; a journey from
		// another provider (or one without a session) cannot be continued here.
		if (!IsOurs(currentJourney.ProviderId))
		{
			return JourneyResult.NotSuitable("vvo_continuation_other_provider");
		}

		if (string.IsNullOrWhiteSpace(currentJourney.Context))
		{
			return JourneyResult.NotSuitable("vvo_continuation_context_missing");
		}

		count = Math.Clamp(count, 1, MaxContinuationResults);

		var request =
			new VvoPrevNextRequest
			{
				Origin = query.From.Id ?? string.Empty,
				Destination = query.To.Id ?? string.Empty,
				SessionId = currentJourney.Context,
				Time = query.DateTime,
				IsArrivalTime = query.SearchMode == JourneySearchMode.Arrival,
				ShortTermChanges = true,
				Via = query.Via?.Id,
				StandardSettings = CreateStandardSettings(query.Routing, query.Via is not null),
				MobilitySettings = CreateMobilitySettings(query.Routing),
				Previous = previous,
				NumberPrevious = previous ? count : 0,
				NumberNext = previous ? 0 : count
			};

		return await TripsAsync(query, timeout => apiClient.GetPreviousNextTripsAsync(request, timeout, cancellationToken), "continuation request", count)
			.ConfigureAwait(false);
	}

	/// <inheritdoc />
	public async Task<JourneyResult> GetLegAlternativeAsync(JourneyQuery query, Journey journey, int legIndex,
		bool previous, CancellationToken cancellationToken = default)
	{
		if (CheckEndpoints(query.From, query.To, query.Via) is { } unsuitable) return unsuitable;

		if (!IsOurs(journey.ProviderId)
			|| string.IsNullOrWhiteSpace(journey.Context)
			|| string.IsNullOrWhiteSpace(journey.Id))
		{
			return JourneyResult.NotSuitable("vvo_continuation_context_missing");
		}

		if (legIndex < 0
			|| legIndex >= journey.Legs.Count
			|| string.IsNullOrWhiteSpace(journey.Legs[legIndex].Id))
		{
			return JourneyResult.NotSuitable("vvo_leg_missing_id");
		}

		var request =
			new VvoPrevNextMoveRequest
			{
				Origin = query.From.Id!,
				Destination = query.To.Id!,
				SessionId = journey.Context,
				RouteId = journey.Id,
				PartialRouteId = journey.Legs[legIndex].Id!,
				Time = query.DateTime,
				Via = query.Via is { IsStation: true } ? query.Via.Id : null,
				StandardSettings = CreateStandardSettings(query.Routing, query.Via is not null),
				MobilitySettings = CreateMobilitySettings(query.Routing),
				Previous = previous
			};

		return await TripsAsync(query, timeout => apiClient.GetLegAlternativeAsync(request, timeout, cancellationToken), "leg alternative request")
			.ConfigureAwait(false);
	}

	/// <inheritdoc />
	public Uri? GetJourneyDocumentUri(JourneyQuery query, Journey journey) => PdfAttempts(query, journey)?[0].Uri;

	/// <summary>The addresses of the PDF of a journey, the most complete one first; null when the VVO cannot have it.</summary>
	private static IReadOnlyList<VvoApiClient.VvoPdfAttempt>? PdfAttempts(JourneyQuery query, Journey journey)
	{
		if (CheckEndpoints(query.From, query.To, query.Via) is not null
			|| !IsOurs(journey.ProviderId)
			|| string.IsNullOrWhiteSpace(journey.Context)
			|| string.IsNullOrWhiteSpace(journey.Id))
		{
			return null;
		}

		return VvoApiClient.BuildTripPdfAttempts(journey.Id, journey.Context, query.From.Id!, query.To.Id!,
			query.DateTime, query.SearchMode == JourneySearchMode.Arrival, query.Via?.Id,
			CreateStandardSettings(query.Routing, query.Via is not null), CreateMobilitySettings(query.Routing));
	}

	/// <inheritdoc />
	public async Task<JourneyDocument?> GetJourneyDocumentAsync(JourneyQuery query, Journey journey,
		CancellationToken cancellationToken = default)
	{
		DiagnosticLog.Write(
			$"[VVO PDF] journey Id={journey.Id} SessionId={journey.Context} provider={journey.ProviderId} "
			+ $"from={query.From.Id} to={query.To.Id} via={query.Via?.Id} time={query.DateTime:O} arrival={query.SearchMode == JourneySearchMode.Arrival}");

		if (PdfAttempts(query, journey) is not { } attempts)
		{
			DiagnosticLog.Write("[VVO PDF] not asked: endpoints, provider, session or route id missing");

			return null;
		}

		byte[]? pdf =
			await apiClient
				.DownloadTripPdfAsync(attempts, ApiClient.TimeLimit(query.TimeoutSeconds),
					cancellationToken).ConfigureAwait(false);

		return pdf is null ? null : new JourneyDocument(pdf, $"journey-{journey.Id}.pdf");
	}

	/// <summary>Issued by the VVO, or by nobody in particular (stored before provider ids existed).</summary>
	private static bool IsOurs(string? providerId) =>
		string.IsNullOrWhiteSpace(providerId) || string.Equals(providerId, VvoProviderInfo.Id, StringComparison.OrdinalIgnoreCase);

	/// <summary>
	/// The provider only answers for places it issued; its PointFinder ids name stops, addresses, points of interest and
	/// coordinates.
	/// </summary>
	private static JourneyResult? CheckEndpoints(Location from, Location to, Location? via = null)
	{
		if (!IsOurs(from.ProviderId) || !IsOurs(to.ProviderId) || !IsOurs(via?.ProviderId))
		{
			return JourneyResult.NotSuitable("vvo_endpoint_other_provider");
		}

		return via is { IsRoutable: false } ? JourneyResult.NotSuitable("vvo_via_missing_id")
			: !from.IsRoutable ? JourneyResult.NotSuitable("vvo_origin_missing_id")
			: !to.IsRoutable ? JourneyResult.NotSuitable("vvo_destination_missing_id")
			: null;
	}

	/// <summary>
	/// One trip request and its answer: no answer is a failure, an answer without routes an empty result, otherwise the
	/// mapped journeys, all of them unless <paramref name="limit"/> is given (the journey service trims from the right
	/// end for the search mode).
	/// </summary>
	private static async Task<JourneyResult> TripsAsync(JourneyQuery query,
		Func<TimeSpan, Task<VvoTripResponse?>> request, string what, int? limit = null)
	{
		try
		{
			VvoTripResponse? response =
				await request(ApiClient.TimeLimit(query.TimeoutSeconds)).ConfigureAwait(false);

			if (response is null) return JourneyResult.Failure("vvo_no_response");

			if (response.Routes.Count == 0) return JourneyResult.Success([]);

			IReadOnlyList<Journey> journeys =
				VvoJourneyMapper.Map(response, query.From, query.To, query.DateTime, query.SearchMode == JourneySearchMode.Arrival, query.Routing.Pace);

			RememberRouting(journeys, query.Routing);

			return JourneyResult.Success(limit is { } maximum && journeys.Count > maximum ? [.. journeys.Take(maximum)] : journeys);
		}
		catch (ApiException ex)
		{
			DiagnosticLog.Write($"VVO {what} failed: {ex}");

			// The detail says what the service answered, or the cause when there was no answer.
			return JourneyResult.Failure(
				string.IsNullOrWhiteSpace(ex.Message) ? "vvo_service_unreachable" : "vvo_service_error", ex.Detail);
		}
		catch (Exception ex) when (ex is not OperationCanceledException)
		{
			DiagnosticLog.Write($"VVO {what} failed: {ex}");

			return JourneyResult.Failure("vvo_response_unreadable", ex.Message);
		}
	}

	private static readonly ConditionalWeakTable<object, RoutingPreferences> RoutingByRoute = [];

	private static void RememberRouting(IReadOnlyList<Journey> journeys, RoutingPreferences routing)
	{
		foreach (Journey journey in journeys)
		{
			if (journey.ProviderData is { } route)
			{
				RoutingByRoute.AddOrUpdate(route, routing);
			}
		}
	}

	/// <summary>The routing the journey was found with (the follow search must repeat it), or null for the default.</summary>
	private static RoutingPreferences? RoutingOf(Journey journey) =>
		journey.ProviderData is { } route && RoutingByRoute.TryGetValue(route, out RoutingPreferences? routing) ? routing : null;

	private static int GetTrackingMatchScore(Journey expected, Journey actual, bool strictStops)
	{
		if (!string.Equals(expected.From.Id, actual.From.Id,
			StringComparison.OrdinalIgnoreCase) || !string.Equals(expected.To.Id, actual.To.Id,
			StringComparison.OrdinalIgnoreCase) || expected.Legs.Count != actual.Legs.Count)
		{
			return 0;
		}

		int score = 10;

		for (int i = 0; i < expected.Legs.Count; i++)
		{
			JourneyLeg expectedLeg = expected.Legs[i];
			JourneyLeg actualLeg = actual.Legs[i];

			if (expectedLeg.Mode != actualLeg.Mode
				|| !string.Equals(expectedLeg.Line?.Name, actualLeg.Line?.Name,
					StringComparison.OrdinalIgnoreCase)
				|| !string.Equals(expectedLeg.From.Id, actualLeg.From.Id, StringComparison.OrdinalIgnoreCase)
				|| !string.Equals(expectedLeg.To.Id, actualLeg.To.Id, StringComparison.OrdinalIgnoreCase))
			{
				return 0;
			}

			score += 10;

			if (!string.IsNullOrWhiteSpace(expectedLeg.Id) && expectedLeg.Id == actualLeg.Id) score += 2;

			if (strictStops && expectedLeg.Stops.Count > 0 && actualLeg.Stops.Count > 0)
			{
				if (!expectedLeg.Stops.Select(stop => stop.Station.Id)
					.SequenceEqual(actualLeg.Stops.Select(stop => stop.Station.Id), StringComparer.OrdinalIgnoreCase))
				{
					return 0;
				}

				score += 5;
			}
		}

		return score;
	}

	private static double GetScheduledTimeDeltaSeconds(Journey expected, Journey actual)
	{
		double totalSeconds = 0;

		int count = Math.Min(expected.Legs.Count, actual.Legs.Count);

		for (int i = 0; i < count; i++)
		{
			JourneyLeg expectedLeg = expected.Legs[i];

			JourneyLeg actualLeg = actual.Legs[i];

			if (expectedLeg.ScheduledDeparture is { } expectedDeparture
				&& actualLeg.ScheduledDeparture is { } actualDeparture)
			{
				totalSeconds += Math.Abs((expectedDeparture - actualDeparture).TotalSeconds);
			}

			if (expectedLeg.ScheduledArrival is { } expectedArrival
				&& actualLeg.ScheduledArrival is { } actualArrival)
			{
				totalSeconds += Math.Abs((expectedArrival - actualArrival).TotalSeconds);
			}
		}

		return totalSeconds;
	}

	/// <summary>
	/// With alternative stops allowed the VVO takes a stop five minutes away for the stopover itself and answers with a
	/// journey that never gets there, so a search through one goes without them.
	/// </summary>
	private static VvoStandardSettings CreateStandardSettings(RoutingPreferences? routing, bool through = false)
	{
		routing ??= RoutingPreferences.Default;

		ModeFilter modes = routing.Modes == ModeFilter.None ? ModeFilter.All : routing.Modes;

		return new VvoStandardSettings
		{
			MaxChanges = routing.MaxTransfers.ToString(),
			// Its "VeryFast" is 15 km/h: changes nobody makes on foot.
			WalkingSpeed = (routing.Pace == WalkingPace.VeryFast ? WalkingPace.Fast : routing.Pace).ToString(),
			FootpathToStop = Math.Clamp(routing.FootpathMinutes, 0, 30),
			IncludeAlternativeStops = routing.AlternativeStops && !through,
			ExtraCharge =
				routing.ExtraCharge switch
				{
					ExtraChargeFilter.None => "None",
					ExtraChargeFilter.LocalTraffic => "LocalTraffic",
					_ => string.Empty
				},
			ModesOfTransport = VvoModeMapper.Names(modes)
		};
	}

	private static VvoMobilitySettings CreateMobilitySettings(RoutingPreferences? routing)
	{
		routing ??= RoutingPreferences.Default;

		// "Individual" is the provider's profile for single switches (no stairs, no escalators,
		// fewest transfers); the preset profiles replace them.
		bool individual =
			routing.Accessibility == AccessibilityNeed.None
			&& (routing.AvoidStairs
				|| routing.AvoidEscalators
				|| routing.FewestTransfers
				|| routing.Entrance != EntranceNeed.Any);

		return new VvoMobilitySettings
		{
			MobilityRestriction = individual ? "Individual" : routing.Accessibility.ToString(),
			SolidStairs = !routing.AvoidStairs,
			Escalators = !routing.AvoidEscalators,
			LeastChange = routing.FewestTransfers,
			Entrance = routing.Entrance.ToString()
		};
	}
}
