using DDjourneys.Core.Diagnostics;
using System.Globalization;
using DDjourneys.Core.Models;
using DDjourneys.Core.Providers.Abstractions;
using DDjourneys.Core.Providers.Vvo.Mapping;
using DDjourneys.Core.Providers.Vvo.Models;
using DDjourneys.Core.Providers.Vvo.Requests;

namespace DDjourneys.Core.Providers.Vvo;

/// <summary>
/// Departure monitor, route changes, stop lines, nearby stops and tariff zones of the VVO WebAPI
/// (<c>dm</c>, <c>dm/trip</c>, <c>rc</c>, <c>rc/lines</c>, <c>stt/lines</c>, <c>map/pins</c>, <c>map/polygons</c>).
/// Failures are thrown (<see cref="Api.ApiException"/>); a service that answers "no data" gives an empty result.
/// </summary>
public sealed class VvoNetworkProvider :
	IDepartureProvider,
	INetworkInfoProvider,
	IStopAreaProvider,
	IProviderDescriptor
{
	private static readonly TimeSpan MaxZoneAge = TimeSpan.FromHours(24);

	/// <summary>How long the copy on disk serves without asking the service.</summary>
	private static readonly TimeSpan MaxKeptZoneAge = TimeSpan.FromDays(7);

	private static readonly TimeSpan ZoneTimeout = TimeSpan.FromSeconds(60);

	private readonly VvoApiClient _apiClient;
	private readonly SemaphoreSlim _zoneGate = new(1, 1);
	private IReadOnlyList<ZonePolygon>? _zones;
	private DateTimeOffset _zonesExpire;

	public VvoNetworkProvider(VvoApiClient apiClient)
	{
		_apiClient = apiClient;
	}

	/// <summary>Where the tariff zone answer is kept between starts (null: memory only).</summary>
	public string? ZoneFile { get; init; }

	/// <inheritdoc />
	public ProviderInfo Info => VvoProviderInfo.Value;

	/// <inheritdoc />
	public async Task<DepartureBoard> GetDeparturesAsync(DepartureQuery query,
		CancellationToken cancellationToken = default)
	{
		if (string.IsNullOrWhiteSpace(query.Stop.Id)) return DepartureBoard.Empty;

		// The time of the board, in the forms the service reads: ISO in UTC first, the Microsoft date second.
		// A board that starts long before the wanted time means the service ignored the time (it answers for
		// now when it cannot read it): then the other form is tried, once. A time that has gone is asked once:
		// the service never shows the past ("time was expired and corrected to current time", in every form),
		// so the other forms only added round trips (DepartureService asks TRIAS for past boards first).
		string?[] forms =
			query.Time is { } wanted
				? wanted < DateTimeOffset.Now - TimeSpan.FromMinutes(2)
					? [wanted.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture)]
					:
				[
					wanted.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture),
					$"/Date({wanted.ToUnixTimeMilliseconds()}+0000)/",
					wanted.ToString("yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture),
					$"/Date({wanted.ToUnixTimeMilliseconds()}{(wanted.Offset < TimeSpan.Zero ? '-' : '+')}{Math.Abs(wanted.Offset.Hours):00}{Math.Abs(wanted.Offset.Minutes):00})/",
					wanted.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture)]
				: [null];

		DepartureBoard best = DepartureBoard.Empty;
		List<DepartureBoard> closest = [];
		bool found = false;

		foreach (string? form in forms)
		{
			VvoDepartureResponse? response =
				await _apiClient.GetDeparturesAsync(
					new VvoDepartureRequest
					{
						StopId = query.Stop.Id,
						Limit = Math.Clamp(query.Limit, 1, 60),
						Time = form,
						IsArrival = query.IsArrival,
						ModesOfTransport = ModesOf(query.Modes)
					},
					Timeout(query.TimeoutSeconds),
					cancellationToken).ConfigureAwait(false);

			DepartureBoard board =
				response is null
					? DepartureBoard.Empty
					: VvoNetworkMapper.MapBoard(response, query.Stop, query.IsArrival);

			best = board;

			if (query.Time is not { } at) break;

			bool past = at < DateTimeOffset.Now - TimeSpan.FromMinutes(2);

			// An empty board for a time in the past is the service not reading the time, not a quiet stop: the other
			// forms are tried. An empty board for a time to come is a quiet stop.
			if (board.Departures.Count == 0)
			{
				DiagnosticLog.Write($"[VVO] board for {at:dd.MM. HH:mm} asked as '{form}': empty{(past ? ", trying the other form" : string.Empty)}");

				if (!past) break;

				continue;
			}

			closest.Add(board);

			// The expected time: a board may start with a vehicle that was due long before the wanted time.
			DateTimeOffset first = board.Departures[0].Effective;

			// Read: the board starts at the wanted time (a little before it). Not read: it starts
			// long before, or - for a time in the past - at "now", which is what the service answers for a time it
			// does not understand (the departures of the past are served only when the time is read).
			bool read = first >= at - TimeSpan.FromMinutes(10) && (!past || first <= at + TimeSpan.FromMinutes(45));

			DiagnosticLog.Write($"[VVO] board for {at:dd.MM. HH:mm} asked as '{form}': {board.Departures.Count} rows from {first:dd.MM. HH:mm} to {board.Departures[^1].Scheduled:HH:mm}, {(read ? "read" : "not read")}");

			if (read)
			{
				found = true;

				break;
			}
		}

		// Nothing read: the board that comes closest to the wanted time.
		if (!found && query.Time is { } target && closest.Count > 0)
		{
			best = closest.OrderBy(board => (board.Departures[0].Effective - target).Duration()).First();
		}

		return best;
	}

	/// <inheritdoc />
	public async Task<IReadOnlyList<RunStop>> GetRunAsync(Departure departure, int timeoutSeconds = 15,
		CancellationToken cancellationToken = default)
	{
		// Without the course's geometry (about 40 % of the answer): nobody draws it from here.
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

	/// <summary>The run answer behind a departure, whichever of the request forms the service takes.</summary>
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

		VvoRunResponse? response = await _apiClient.GetDepartureRunAsync(
			_apiClient.BuildRunAttempts(departure.Id, departure.StopId, departure.IsArrival, token, mapData), Matches,
			Timeout(timeoutSeconds), cancellationToken).ConfigureAwait(false);

		return response;
	}

	/// <inheritdoc />
	public async Task<DisruptionReport> GetDisruptionsAsync(bool exactShortTerm = false,
		CancellationToken cancellationToken = default)
	{
		// "shortterm" means "include short-term changes" (kiliankoe/vvo docs), so the full list always asks for them.
		Task<VvoRouteChangesResponse?> full = AskRouteChangesAsync(true, cancellationToken);

		if (!exactShortTerm)
		{
			VvoRouteChangesResponse? response = await full.ConfigureAwait(false);

			return response is null ? DisruptionReport.Empty : VvoNetworkMapper.MapDisruptions(response);
		}

		// Short-term = what the full list has beyond the list without short-term changes; the Type field cannot be relied on for it
		// (the page's short-term switch kept nothing).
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
		_apiClient.GetRouteChangesAsync(new VvoRouteChangesRequest { ShortTerm = shortTerm },
			cancellationToken: cancellationToken);

	/// <inheritdoc />
	public async Task<IReadOnlyList<DisruptionLine>> GetDisruptedLinesAsync(
		CancellationToken cancellationToken = default)
	{
		VvoChangedLinesResponse? response =
			await _apiClient.GetChangedLinesAsync(cancellationToken: cancellationToken).ConfigureAwait(false);

		return response is null ? [] : [.. response.Lines.Select(VvoNetworkMapper.MapLine)
				.OfType<DisruptionLine>()];
	}

	/// <inheritdoc />
	public async Task<IReadOnlyList<StopLine>> GetStopLinesAsync(Location stop,
		CancellationToken cancellationToken = default)
	{
		if (string.IsNullOrWhiteSpace(stop.Id)) return [];

		VvoStopLinesResponse? response =
			await _apiClient.GetStopLinesAsync(stop.Id, cancellationToken: cancellationToken)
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

		// The whole view, not a kilometre-capped circle around its centre: a box of the view's own size keeps
		// every stop that is on screen, and the same stop stays in the answer while only the view's edge moves.
		int radius = Math.Clamp(radiusMeters, 100, 10_000);

		// GK4 is metric (scale 1 on the central meridian, about 1.0001 in Saxony): a box in metres is a box here.
		static string Metres(double value) => Math.Round(value).ToString("F0", CultureInfo.InvariantCulture);

		VvoMapPinsResponse? response =
			await _apiClient.GetMapPinsAsync(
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

		List<Location> stops = [];
		int unreadable = 0;

		foreach (string pin in response.Pins)
		{
			if (PinToStop(pin) is { } stop)
			{
				stops.Add(stop);
			}
			else
			{
				unreadable++;
			}
		}

		// The 1.45 factor: the farthest corner of the box is sqrt(2) * radius from its centre (a circle of 1.25 cut
		// the corners off, which looked like stops missing at the edges of the view).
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

		DiagnosticLog.Write($"[Stops] VVO map/pins read: {stops.Count} stops of {response.Pins.Count} pins ({unreadable} not stops), {result.Count} inside the box");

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
	/// A map pin as a stop. The layout of a pin is not documented: the name is the first text field that is neither
	/// the id nor a number, the position the first two numbers in the GK4 range (either order), a stop has a DHID
	/// id and a type that is empty or says stop.
	/// </summary>
	private static Location? PinToStop(string? pin)
	{
		if (pin is null) return null;

		string[] fields = pin.Split('|');

		if (fields.Length < 6 || !IsStopId(fields[0])) return null;

		string type = fields[1].Trim();

		if (type.Length > 0 && !type.Equals("stop", StringComparison.OrdinalIgnoreCase) && !type.Equals("s", StringComparison.OrdinalIgnoreCase))
		{
			return null;
		}

		string? name =
			fields.Skip(2).Select(field => field.Trim())
				.FirstOrDefault(field => field.Length > 0 && !double.TryParse(field, NumberStyles.Float, CultureInfo.InvariantCulture, out _));

		string? place = fields.Length > 3 && fields[2].Trim() is { Length: > 0 } p && p != name ? p : null;

		List<string> numbers =
			[.. fields.Skip(2).Where(field => double.TryParse(field, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) && v >= 100_000)];

		if (string.IsNullOrWhiteSpace(name)
			|| numbers.Count < 2
			|| !VvoCoordinateConverter.TryFromPointFields(numbers[0], numbers[1], out (double Latitude, double Longitude) position))
		{
			return null;
		}

		// The place column comes before the name in a PointFinder entry; when it is the name's field, none.
		int nameIndex = Array.IndexOf(fields, name);

		return new Location
		{
			Id = VvoZonePlans.OneId(fields[0]),
			ProviderId = VvoProviderInfo.Id,
			Name = name,
			Kind = PlaceKind.Stop,
			Place = nameIndex > 2 ? VvoPlaces.Resolve(fields[2], PlaceKind.Stop) : place ?? string.Empty,
			Latitude = position.Latitude,
			Longitude = position.Longitude
		};
	}

	/// <inheritdoc />
	public async Task<IReadOnlyList<TariffZoneShape>> GetTariffZonesAsync(
		CancellationToken cancellationToken = default)
	{
		IReadOnlyList<ZonePolygon> zones = await LoadZonesAsync(cancellationToken).ConfigureAwait(false);

		// Zone-number order: the same picture on every load, whatever the wire order was.
		return
			(IReadOnlyList<TariffZoneShape>)[.. zones.Select(ToShape).OfType<TariffZoneShape>()
					.OrderBy(shape => shape.Number)];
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

			// The answer is about 430 KB and the service never compresses it: asked on every first stop of a start it
			// cost seconds on a slow connection, beside the board. The zones change about once a year, so a copy on disk
			// serves for a week, and an older copy still serves whenever the service cannot be reached.
			(IReadOnlyList<ZonePolygon> Zones, DateTimeOffset Written)? kept =
				await Task.Run(ReadKeptZones, cancellationToken).ConfigureAwait(false);

			if (kept is { } fresh && DateTimeOffset.UtcNow - fresh.Written < MaxKeptZoneAge)
			{
				_zones = fresh.Zones;
				_zonesExpire = fresh.Written + MaxKeptZoneAge;

				return fresh.Zones;
			}

			string json;

			try
			{
				// 430 KB do not fit the 15 s default at 30 KB/s (measured: every try ran out of time and was paid again
				// at the next stop): a minute, and not cancelled by a caller who moved on - the copy serves everyone after.
				json = await _apiClient.GetTariffPolygonsJsonAsync(ZoneTimeout, CancellationToken.None)
					.ConfigureAwait(false);
			}
			catch (Exception ex) when (kept is { } stale && ex is not OperationCanceledException)
			{
				DiagnosticLog.Write($"[Zones] the service failed ({ex.GetType().Name}); the copy of {stale.Written:d} stands");

				_zones = stale.Zones;
				_zonesExpire = DateTimeOffset.UtcNow + TimeSpan.FromMinutes(10);

				return stale.Zones;
			}

			VvoMapPolygonsResponse? response = VvoApiClient.ParseTariffPolygons(json);

			IReadOnlyList<ZonePolygon> zones =
				[.. (response?.Polygons ?? []).Select(ZonePolygon.Parse).OfType<ZonePolygon>()];

			// An answer without zones is a bad answer, not a network without zones: it is not kept, so the next
			// ask tries again (the rule of every cache here - empty answers and failures are never cached).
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
			IReadOnlyList<ZonePolygon> zones =
				[.. (VvoApiClient.ParseTariffPolygons(File.ReadAllText(file))?.Polygons ?? [])
					.Select(ZonePolygon.Parse).OfType<ZonePolygon>()];

			return zones.Count > 0 ? (zones, written) : null;
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
		{
			DiagnosticLog.Write($"[Zones] the kept copy is unreadable: {ex.Message}");

			return null;
		}
	}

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

	private static IReadOnlyList<string>? ModesOf(ModeFilter modes) =>
		modes is ModeFilter.None or ModeFilter.All ? null : [.. Enum.GetValues<ModeFilter>()
				.Where(mode => mode is not ModeFilter.None and not ModeFilter.All && modes.HasFlag(mode))
				.Select(mode => mode.ToString())];

	private static TimeSpan Timeout(int seconds) => TimeSpan.FromSeconds(Math.Clamp(seconds, 5, 60));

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
			zone.Zone.Name,
			zone.Zone.Color,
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

	/// <summary>A tariff zone with its outline in GK4 (easting, northing).</summary>
	private sealed class ZonePolygon
	{
		private ZonePolygon(TariffZone zone, IReadOnlyList<(double X, double Y)[]> rings, (double X, double Y)? centre)
		{
			Zone = zone;
			Rings = rings;
			Centre = centre;
		}

		public TariffZone Zone { get; }

		/// <summary>The label position, when the wire names one.</summary>
		public (double X, double Y)? Centre { get; }

		/// <summary>The closed outlines in GK4 (easting, northing), one for every part of the zone.</summary>
		public IReadOnlyList<(double X, double Y)[]> Rings { get; }

		/// <summary>
		/// "zone|name|#colour|centreN|centreE|n|e|n|e|..."; values with decimals are WGS84 degrees. A zone of several
		/// parts has their outlines one after the other, each back at its own first point (read as one, a wedge ran
		/// from Bischofswerda to its next part).
		/// </summary>
		public static ZonePolygon? Parse(string? raw)
		{
			if (raw is null) return null;

			string[] fields = raw.Split('|');

			if (fields.Length < 11 || string.IsNullOrWhiteSpace(fields[0])) return null;

			double[] numbers =
				[.. fields.Skip(3)
					.Select(
						field => double.TryParse(field, NumberStyles.Float, CultureInfo.InvariantCulture,
							out double value) ? value : double.NaN)];

			// The first pair is the centre of the zone; the rest are the outlines.
			List<(double X, double Y)[]> rings = [];
			List<(double X, double Y)> ring = [];

			for (int i = 2; i + 1 < numbers.Length; i += 2)
			{
				double first = numbers[i];
				double second = numbers[i + 1];

				if (double.IsNaN(first) || double.IsNaN(second)) continue;

				if (first < 1000)
				{
					if (!VvoCoordinateConverter.TryToGk4(first, second, out (double Easting, double Northing) converted))
					{
						continue;
					}

					Add((converted.Easting, converted.Northing));
				}
				else
				{
					Add((second, first));
				}
			}

			// The last outline may be left open.
			if (ring.Count > 0) Add(ring[0]);

			// The centre (the first pair) goes the same way as a ring point, so the label lands inside the zone.
			(double X, double Y)? centre = null;

			if (numbers.Length >= 2 && !double.IsNaN(numbers[0]) && !double.IsNaN(numbers[1]))
			{
				if (numbers[0] < 1000)
				{
					if (VvoCoordinateConverter.TryToGk4(numbers[0], numbers[1], out (double Easting, double Northing) at))
					{
						centre = (at.Easting, at.Northing);
					}
				}
				else
				{
					centre = (numbers[1], numbers[0]);
				}
			}

			if (rings.Count == 0) return null;

			return new ZonePolygon(
				new TariffZone
				{
					Number = fields[0].Trim(),
					Name = fields[1].Trim(),
					Color = string.IsNullOrWhiteSpace(fields[2]) ? null : fields[2].Trim()
				},
				rings,
				centre);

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
