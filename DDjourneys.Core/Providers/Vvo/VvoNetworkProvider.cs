using System.Globalization;
using System.Text.Json;
using DDjourneys.Core.Api;
using DDjourneys.Core.Diagnostics;
using DDjourneys.Core.Models;
using DDjourneys.Core.Providers.Abstractions;
using DDjourneys.Core.Providers.Vvo.Mapping;
using DDjourneys.Core.Providers.Vvo.Models;
using DDjourneys.Core.Providers.Vvo.Requests;

namespace DDjourneys.Core.Providers.Vvo;

/// <summary>
/// Departure monitor, route changes, stop lines, nearby stops and tariff zones of the VVO WebAPI
/// (<c>dm</c>, <c>dm/trip</c>, <c>rc</c>, <c>stt/lines</c>, <c>map/pins</c>, <c>map/polygons</c>).
/// Failures are thrown (<see cref="ApiException"/>); a service that answers "no data" gives an empty result.
/// </summary>
public sealed class VvoNetworkProvider(VvoApiClient apiClient) :
	IDepartureProvider,
	INetworkInfoProvider,
	IStopAreaProvider,
	IProviderDescriptor
{
	private static readonly TimeSpan MaxZoneAge = TimeSpan.FromHours(24);

	/// <summary>How long the copy on disk serves without asking the service.</summary>
	private static readonly TimeSpan MaxKeptZoneAge = TimeSpan.FromDays(7);

	private static readonly TimeSpan ZoneTimeout = TimeSpan.FromSeconds(60);

	private readonly SemaphoreSlim _zoneGate = new(1, 1);
	private IReadOnlyList<ZonePolygon>? _zones;
	private DateTimeOffset _zonesExpire;

	/// <summary>Where the tariff zone answer is kept between starts (null: memory only).</summary>
	public string? ZoneFile { get; init; }

	/// <inheritdoc />
	public ProviderInfo Info => VvoProviderInfo.Value;

	/// <inheritdoc />
	public async Task<DepartureBoard> GetDeparturesAsync(DepartureQuery query,
		CancellationToken cancellationToken = default)
	{
		if (string.IsNullOrWhiteSpace(query.Stop.Id)) return DepartureBoard.Empty;

		VvoDepartureResponse? response =
			await apiClient.GetDeparturesAsync(
				new VvoDepartureRequest
				{
					StopId = query.Stop.Id,
					Limit = Math.Clamp(query.Limit, 1, 60),
					Time = query.Time is { } wanted ? VvoApiClient.IsoUtc(wanted) : null,
					IsArrival = query.IsArrival,
					ModesOfTransport = query.Modes is ModeFilter.None or ModeFilter.All ? null : VvoModeMapper.Names(query.Modes)
				},
				ApiClient.TimeLimit(query.TimeoutSeconds),
				cancellationToken).ConfigureAwait(false);

		DepartureBoard board =
			response is null ? DepartureBoard.Empty : VvoNetworkMapper.MapBoard(response, query.Stop, query.IsArrival);

		if (query.Time is { } at)
		{
			DiagnosticLog.Write($"[VVO] board for {at:dd.MM. HH:mm}: {board.Departures.Count} rows from {board.Departures.FirstOrDefault()?.Effective:dd.MM. HH:mm}");
		}

		return board;
	}

	/// <inheritdoc />
	public async Task<IReadOnlyList<RunStop>> GetRunAsync(Departure departure, int timeoutSeconds = 15,
		CancellationToken cancellationToken = default)
	{
		VvoRunResponse? response =
			await GetRunResponseAsync(departure, timeoutSeconds, mapData: false, cancellationToken).ConfigureAwait(false);

		return response is null ? [] : VvoNetworkMapper.MapRun(response);
	}

	/// <inheritdoc />
	public async Task<RunDetail> GetRunDetailAsync(Departure departure, int timeoutSeconds = 15,
		CancellationToken cancellationToken = default)
	{
		VvoRunResponse? response =
			await GetRunResponseAsync(departure, timeoutSeconds, mapData: true, cancellationToken).ConfigureAwait(false);

		return response is null ? new RunDetail([]) : new RunDetail(VvoNetworkMapper.MapRun(response))
			{
				Path = VvoPathMapper.MapRunPath(response)
			};
	}

	/// <summary>The run answer behind a departure; <paramref name="mapData"/> is about 40 % of it.</summary>
	private async Task<VvoRunResponse?> GetRunResponseAsync(Departure departure, int timeoutSeconds, bool mapData,
		CancellationToken cancellationToken)
	{
		if (string.IsNullOrWhiteSpace(departure.StopId)) return null;

		// tripid names the line's course, not one run (kiliankoe's webapi.md, "Run identity"): the run is the
		// next real-time departure at stopid at or after time. So the time is the run's own real-time
		// departure here, a minute early, and the answer is checked against its scheduled time.
		DateTimeOffset token = departure.Effective.AddSeconds(-60);

		DiagnosticLog.Write(
			$"[VVO run] departure trip '{departure.Id}' stop {departure.StopId} line {departure.Line.Name} "
			+ $"scheduled {departure.Scheduled:O} realtime {departure.Realtime:O} arrival {departure.IsArrival} "
			+ $"now {DateTimeOffset.UtcNow:O} token {token:O} ({(token < DateTimeOffset.UtcNow ? "past" : "future")})");

		bool Matches(VvoRunResponse candidate)
		{
			VvoRunStop? current =
				candidate.Stops.FirstOrDefault(
					stop => string.Equals(stop.Position, "Current", StringComparison.OrdinalIgnoreCase));

			if (current?.Time is not { } scheduled)
			{
				DiagnosticLog.Write($"[VVO run] no 'Current' stop with a time in the answer ({candidate.Stops.Count} stops); taken as is");

				return candidate.Stops.Count > 0;
			}

			bool same = Math.Abs((scheduled - departure.Scheduled).TotalSeconds) < 90;

			DiagnosticLog.Write(
				$"[VVO run] Current '{current.Name}' scheduled {scheduled:O}, wanted {departure.Scheduled:O}: {(same ? "same run" : "DIFFERENT run")}");

			return same;
		}

		return await apiClient.GetDepartureRunAsync(departure.Id, departure.StopId, departure.IsArrival, token, mapData,
			Matches, ApiClient.TimeLimit(timeoutSeconds), cancellationToken).ConfigureAwait(false);
	}

	/// <inheritdoc />
	public async Task<DisruptionReport> GetDisruptionsAsync(bool exactShortTerm = false,
		CancellationToken cancellationToken = default)
	{
		// "shortterm" means "include short-term changes": the full list always asks for them.
		Task<VvoRouteChangesResponse?> full = AskRouteChangesAsync(true, cancellationToken);

		if (!exactShortTerm)
		{
			VvoRouteChangesResponse? response = await full.ConfigureAwait(false);

			return response is null ? DisruptionReport.Empty : VvoNetworkMapper.MapDisruptions(response);
		}

		// Short-term = what the full list has beyond the list without short-term changes: the Type field does not tell.
		Task<VvoRouteChangesResponse?> plannedOnly = AskRouteChangesAsync(false, cancellationToken);
		await Task.WhenAll(full, plannedOnly).ConfigureAwait(false);

		if (full.Result is not { } all) return DisruptionReport.Empty;

		if (plannedOnly.Result is not { } withoutShortTerm)
		{
			// No list to compare with: the Type field is all there is.
			return VvoNetworkMapper.MapDisruptions(all);
		}

		HashSet<string> planned = [.. withoutShortTerm.Changes.Select(change => change.Id).OfType<string>()];
		DisruptionReport report = VvoNetworkMapper.MapDisruptions(all, planned);

		DiagnosticLog.Write($"[Disruptions] rc: {all.Changes.Count} with short-term changes, {planned.Count} without, {report.Changes.Count(change => !change.IsPlanned)} short-term; types {string.Join(", ", all.Changes.GroupBy(change => change.Type ?? "-").Select(group => $"{group.Key} {group.Count()}"))}");

		return report;
	}

	private Task<VvoRouteChangesResponse?> AskRouteChangesAsync(bool shortTerm, CancellationToken cancellationToken) =>
		apiClient.GetRouteChangesAsync(new VvoRouteChangesRequest { ShortTerm = shortTerm },
			cancellationToken: cancellationToken);

	/// <inheritdoc />
	public async Task<IReadOnlyList<StopLine>> GetStopLinesAsync(Location stop,
		CancellationToken cancellationToken = default)
	{
		if (string.IsNullOrWhiteSpace(stop.Id)) return [];

		VvoStopLinesResponse? response =
			await apiClient.GetStopLinesAsync(stop.Id, cancellationToken: cancellationToken)
				.ConfigureAwait(false);

		return response is null ? [] : VvoNetworkMapper.MapStopLines(response);
	}

	/// <inheritdoc />
	public async Task<IReadOnlyList<NearbyStop>> GetStopsAroundAsync(double latitude, double longitude,
		int radiusMeters, int limit, CancellationToken cancellationToken = default) =>
		[.. (await GetNearbyStopsAsync(latitude, longitude, radiusMeters, cancellationToken).ConfigureAwait(false)).Take(limit)];

	/// <inheritdoc />
	public async Task<IReadOnlyList<NearbyStop>> GetNearbyStopsAsync(double latitude, double longitude,
		int radiusMeters = 500, CancellationToken cancellationToken = default)
	{
		if (!VvoCoordinateConverter.TryToGk4(latitude, longitude,
			out (double Easting, double Northing) centre))
		{
			return [];
		}

		// A box of the view's own size: every stop that is on screen.
		int radius = Math.Clamp(radiusMeters, 100, 10_000);

		// GK4 is metric (scale 1 on the central meridian, about 1.0001 in Saxony): a box in metres is a box here.
		static string Metres(double value) => Math.Round(value).ToString("F0", CultureInfo.InvariantCulture);

		VvoMapPinsResponse? response =
			await apiClient.GetMapPinsAsync(
				new VvoMapPinsRequest
				{
					SouthWestLatitude = Metres(centre.Northing - radius),
					SouthWestLongitude = Metres(centre.Easting - radius),
					NorthEastLatitude = Metres(centre.Northing + radius),
					NorthEastLongitude = Metres(centre.Easting + radius),
					PinTypes = ["Stop"]
				},
				cancellationToken: cancellationToken).ConfigureAwait(false);

		if (response is null)
		{
			DiagnosticLog.Write($"[Stops] VVO map/pins gave no answer for the box around {latitude:F5},{longitude:F5} ({radius} m)");

			return [];
		}

		DiagnosticLog.Write($"[Stops] VVO map/pins: {response.Pins.Count} pins for the box around {latitude:F5},{longitude:F5} ({radius} m), status {response.Status?.Code ?? "none"}");

		Location[] stops = [.. response.Pins.Select(PinToStop).OfType<Location>()];

		// The farthest corner of the box is sqrt(2) * radius from its centre.
		List<NearbyStop> result =
			[.. stops
				.Select(
					stop =>
						new NearbyStop
						{
							Stop = stop,
							DistanceMeters = (int)Math.Round(GeoMath.DistanceMeters(latitude, longitude, stop.Latitude!.Value, stop.Longitude!.Value))
						}).Where(nearby => nearby.DistanceMeters <= radius * 1.45)
				.OrderBy(nearby => nearby.DistanceMeters)];

		DiagnosticLog.Write($"[Stops] VVO map/pins read: {stops.Length} stops of {response.Pins.Count} pins, {result.Count} inside the box");

		if (result.Count == 0 && response.Pins.Count > 0)
		{
			DiagnosticLog.Write($"[Stops] VVO map/pins sample: {string.Join(" ;; ", response.Pins.Take(3))}");
		}

		return result;
	}

	/// <summary>A stop pin is named by its DHID ("de:14612:243", seen in the log) or a plain number.</summary>
	private static bool IsStopId(string id) =>
		int.TryParse(id, out _) || id.StartsWith("de:", StringComparison.OrdinalIgnoreCase);

	/// <summary>
	/// A map pin as a stop: "id|type|place|name|coordinate|coordinate|...", the place empty in Dresden. Not documented, so
	/// a pin with one text only is read too (that is the name), and the position is the first two numbers of GK4 size.
	/// </summary>
	internal static Location? PinToStop(string? pin)
	{
		string[] fields = (pin ?? string.Empty).Split('|', StringSplitOptions.TrimEntries);

		if (fields.Length < 6 || !IsStopId(fields[0]) || fields[1].ToLowerInvariant() is not ("" or "stop" or "s")) return null;

		string[] texts = [.. fields.Skip(2).Take(2).Where(field => field.Length > 0 && !double.TryParse(field, NumberStyles.Float, CultureInfo.InvariantCulture, out _))];

		double[] numbers =
			[.. fields.Skip(2)
				.Select(field => double.TryParse(field, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) ? value : 0)
				.Where(value => value >= 100_000).Take(2)];

		if (texts.Length == 0
			|| numbers.Length < 2
			|| !VvoCoordinateConverter.TryFromPair(numbers[0], numbers[1], out (double Latitude, double Longitude) position))
		{
			return null;
		}

		return new Location
		{
			Id = VvoZonePlans.OneId(fields[0]),
			ProviderId = VvoProviderInfo.Id,
			Name = texts[^1],
			Kind = PlaceKind.Stop,
			Place = fields[2].Length == 0 ? VvoPlaces.ImplicitCity : texts.Length > 1 ? texts[0] : string.Empty,
			Latitude = position.Latitude,
			Longitude = position.Longitude
		};
	}

	/// <inheritdoc />
	public async Task<IReadOnlyList<TariffZoneShape>> GetTariffZonesAsync(
		CancellationToken cancellationToken = default)
	{
		IReadOnlyList<ZonePolygon> zones = await LoadZonesAsync(cancellationToken).ConfigureAwait(false);

		return [.. zones.Select(ToShape).OfType<TariffZoneShape>().OrderBy(shape => shape.Number)];
	}

	public async Task<IReadOnlyList<TariffZone>> FindTariffZonesAsync(double latitude, double longitude,
		CancellationToken cancellationToken = default)
	{
		if (!VvoCoordinateConverter.TryToGk4(latitude, longitude,
			out (double Easting, double Northing) point))
		{
			return [];
		}

		IReadOnlyList<ZonePolygon> zones = await LoadZonesAsync(cancellationToken).ConfigureAwait(false);

		// The zones overlap on purpose: a stop in a border area belongs to both.
		return (List<TariffZone>)[.. zones.Where(zone => zone.Contains(point.Easting, point.Northing))
			.Select(zone => zone.Zone).OrderBy(zone => zone.Number, StringComparer.Ordinal)];
	}

	private async Task<IReadOnlyList<ZonePolygon>> LoadZonesAsync(CancellationToken cancellationToken)
	{
		if (_zones is { } cached && DateTimeOffset.UtcNow < _zonesExpire) return cached;

		await _zoneGate.WaitAsync(cancellationToken).ConfigureAwait(false);

		try
		{
			if (_zones is { } again && DateTimeOffset.UtcNow < _zonesExpire) return again;

			// About 430 KB, never compressed, and the zones change about once a year: a copy on disk serves for a week, and
			// an older one whenever the service cannot be reached.
			(IReadOnlyList<ZonePolygon> Zones, DateTimeOffset Written)? kept =
				await Task.Run(ReadKeptZones, cancellationToken).ConfigureAwait(false);

			if (kept is { } fresh && DateTimeOffset.UtcNow - fresh.Written < MaxKeptZoneAge)
			{
				_zones = fresh.Zones;
				_zonesExpire = fresh.Written + MaxKeptZoneAge;

				return fresh.Zones;
			}

			VvoMapPolygonsResponse? response;
			string json;

			try
			{
				// 430 KB do not fit the 15 s default at 30 KB/s; not cancelled by a caller who moved on: the copy serves
				// everyone after.
				(response, json) = await apiClient.GetTariffPolygonsAsync(ZoneTimeout, CancellationToken.None).ConfigureAwait(false);
			}
			catch (Exception ex) when (kept is { } stale && ex is not OperationCanceledException)
			{
				DiagnosticLog.Write($"[Zones] the service failed ({ex.GetType().Name}); the copy of {stale.Written:d} stands");

				_zones = stale.Zones;
				_zonesExpire = DateTimeOffset.UtcNow + TimeSpan.FromMinutes(10);

				return stale.Zones;
			}

			IReadOnlyList<ZonePolygon> zones = ReadZones(response);

			// An answer without zones is a bad answer, not a network without zones: not kept.
			if (zones.Count == 0) return kept?.Zones ?? zones;

			DateTimeOffset now = DateTimeOffset.UtcNow;
			DateTimeOffset expires = response?.ExpirationTime ?? now + MaxZoneAge;

			_zones = zones;
			_zonesExpire = expires > now + MaxZoneAge || expires <= now ? now + MaxZoneAge : expires;

			KeepZones(json);

			return zones;
		}
		finally
		{
			_zoneGate.Release();
		}
	}

	private (IReadOnlyList<ZonePolygon> Zones, DateTimeOffset Written)? ReadKeptZones()
	{
		if (ZoneFile is not { } file || !File.Exists(file)) return null;

		try
		{
			DateTimeOffset written = File.GetLastWriteTimeUtc(file);
			IReadOnlyList<ZonePolygon> zones = ReadZones(VvoApiClient.ParseTariffPolygons(File.ReadAllText(file)));

			return zones.Count > 0 ? (zones, written) : null;
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
		{
			DiagnosticLog.Write($"[Zones] the kept copy is unreadable: {ex.Message}");

			return null;
		}
	}

	private static IReadOnlyList<ZonePolygon> ReadZones(VvoMapPolygonsResponse? response) =>
		[.. (response?.Polygons ?? []).Select(ZonePolygon.Parse).OfType<ZonePolygon>()];

	private void KeepZones(string json)
	{
		if (ZoneFile is not { } file) return;

		try
		{
			Directory.CreateDirectory(Path.GetDirectoryName(file)!);
			File.WriteAllText(file + ".part", json);
			File.Move(file + ".part", file, overwrite: true);
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
		{
			DiagnosticLog.Write($"[Zones] could not keep the copy: {ex.Message}");
		}
	}

	/// <summary>A zone polygon as a map shape: the rings in WGS84, the centre as the label position.</summary>
	private static TariffZoneShape? ToShape(ZonePolygon zone)
	{
		if (!int.TryParse(zone.Zone.Number, NumberStyles.Integer, CultureInfo.InvariantCulture,
			out int number))
		{
			return null;
		}

		(double Latitude, double Longitude) centre =
			zone.Centre is { } at ? VvoCoordinateConverter.FromGk4(at.X, at.Y) : Centroid(zone.Rings[0]);

		return new TariffZoneShape(
			number,
			centre.Latitude,
			centre.Longitude,
			(List<List<(double Latitude, double Longitude)>>)[.. zone.Rings.Select(
				ring => (List<(double Latitude, double Longitude)>)[.. ring
					.Select(point => VvoCoordinateConverter.FromGk4(point.X, point.Y))])]);
	}

	private static (double Latitude, double Longitude) Centroid((double X, double Y)[] ring)
	{
		double x = 0, y = 0;

		foreach ((double X, double Y) point in ring)
		{
			x += point.X;
			y += point.Y;
		}

		return VvoCoordinateConverter.FromGk4(x / ring.Length, y / ring.Length);
	}

	/// <summary>A tariff zone with its closed outlines in GK4 (easting, northing), one for every part of it.</summary>
	private sealed record ZonePolygon(TariffZone Zone, IReadOnlyList<(double X, double Y)[]> Rings, (double X, double Y)? Centre)
	{
		/// <summary>
		/// "zone|name|#colour|centreN|centreE|n|e|n|e|..."; values with decimals are WGS84 degrees. A zone of several
		/// parts has their outlines one after the other, each back at its own first point.
		/// </summary>
		public static ZonePolygon? Parse(string? raw)
		{
			if (raw is null) return null;

			string[] fields = raw.Split('|');

			if (fields.Length < 11 || string.IsNullOrWhiteSpace(fields[0])) return null;

			List<(double X, double Y)[]> rings = [];
			List<(double X, double Y)> ring = [];

			// The first pair is the centre of the zone; the rest are the outlines.
			(double X, double Y)? centre = PointAt(3);

			for (int i = 5; i + 1 < fields.Length; i += 2)
			{
				if (PointAt(i) is { } point) Add(point);
			}

			// The last outline may be left open.
			if (ring.Count > 0) Add(ring[0]);

			if (rings.Count == 0) return null;

			return new ZonePolygon(
				new TariffZone { Number = fields[0].Trim(), Name = fields[1].Trim() }, rings, centre);

			(double X, double Y)? PointAt(int index)
			{
				if (!double.TryParse(fields[index], NumberStyles.Float, CultureInfo.InvariantCulture, out double first)
					|| !double.TryParse(fields[index + 1], NumberStyles.Float, CultureInfo.InvariantCulture, out double second))
				{
					return null;
				}

				if (first >= 1000) return (second, first);

				return VvoCoordinateConverter.TryToGk4(first, second, out (double Easting, double Northing) converted) ? converted : null;
			}

			// Points come twice in a row here and there; back at the first one, the outline is complete.
			void Add((double X, double Y) point)
			{
				if (ring.Count > 0 && ring[^1] == point) return;

				ring.Add(point);

				if (ring.Count == 1 || ring[0] != point) return;

				if (ring.Count > 3) rings.Add([.. ring]);

				ring.Clear();
			}
		}

		public bool Contains(double x, double y) => Rings.Any(ring => GeoMath.IsInside(ring, (x, y)));
	}
}
