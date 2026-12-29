using System.Globalization;
using System.Text;
using DDjourneys.Core.Contract;
using DDjourneys.Core.Providers.Vvo;
using DDjourneys.Core.Storage;

namespace DDjourneys.Core.Diagnostics;

/// <summary>Which side of the app an interface is on.</summary>
public enum InterfaceKind
{
	/// <summary>A service somebody else runs: the app has to follow whatever it sends.</summary>
	External,

	/// <summary>A format or protocol between parts of the app, or between the app and its own stored data.</summary>
	Internal,

	/// <summary>What other apps may send to this app and what comes back (docs/EXTERNAL_CONTRACT.md).</summary>
	Contract
}

/// <summary>One interface and the version of it this build speaks.</summary>
/// <param name="Id">Stable short name, used in logs and bug reports.</param>
/// <param name="Kind">Who owns the other end.</param>
/// <param name="Name">What it is, in words.</param>
/// <param name="Version">
/// For an interface with an official version (TRIAS, the contract) that version. For the others the app's own
/// revision of how it reads and writes the interface, <c>r1</c>, <c>r2</c>, ...
/// </param>
/// <param name="Endpoint">Where it is, for external interfaces; empty otherwise.</param>
/// <param name="Notes">What the version covers, in one line.</param>
public sealed record InterfaceSchema(string Id, InterfaceKind Kind, string Name, string Version,
	string Endpoint, string Notes);

/// <summary>
/// The versioned list of every interface the app depends on, the same idea as the storage schema
/// (<see cref="StorageMigrator"/>): a bug report names the versions it was made with, so a changed answer
/// of a provider, a changed stored format or a caller that speaks another contract version can be told
/// apart from a plain bug.
/// <para>
/// The revision (<c>rN</c>) of an interface whose owner publishes no version is raised by whoever changes how
/// the app reads or writes it: a new DTO shape, a changed mapping rule, a new required field. The list is shown
/// under Settings, Developer options, and written to the log file when logging starts.
/// </para>
/// </summary>
public static class InterfaceSchemas
{
	/// <summary>VVO WebAPI: stop and address search, trips, departures, lines, notices.</summary>
	public const string VvoWebApiUrl = "https://webapi.vvo-online.de";

	/// <summary>TRIAS endpoint of the VVO (efa).</summary>
	public const string TriasUrl = "https://efa.vvo-online.de/std3/trias";

	/// <summary>Live vehicle positions of the TLMS community network.</summary>
	public const string TlmsUrl = "wss://socket.tlm.solutions";

	/// <summary>Open data of the city of Dresden (OGC API Features).</summary>
	public const string OpenDataUrl = "https://kommisdd.dresden.de/net4/public/ogcapi/collections";

	/// <summary>DVB Schutzengel: the service that follows a journey and sends the notices.</summary>
	public const string SchutzengelUrl = "https://m.dvb.de/schutzengel/";

	/// <summary>CARTO basemap styles, loaded by the vector map (native on Android, the map page elsewhere) when the user set a key.</summary>
	public const string CartoUrl = "https://basemaps.cartocdn.com/gl/";

	/// <summary>The key-less OpenFreeMap vector style: the vector map's basemap without a usable CARTO key.</summary>
	public const string OpenFreeMapUrl = "https://tiles.openfreemap.org/styles/positron";

	/// <summary>Raster tiles of the Leaflet engine (first choice; CARTO's raster tiles are the fallback).</summary>
	public const string OsmTileUrl = "https://tile.openstreetmap.org/";

	/// <summary>The DVB Liniennetzplan page, read for the current standard plan (JPG and PDF links).</summary>
	public const string DvbNetworkMapUrl = VvoNetworkMap.PageUrl;

	/// <summary>Park &amp; ride occupancy of the VVO, as an open-data file.</summary>
	public const string VvoPurUrl = "https://www.vvo-online.de/open_data/PuR.JSON";

	/// <summary>Shared bikes of MOBIbike Dresden (Nextbike), as GBFS discovery names them.</summary>
	public const string GbfsUrl = "https://gbfs.nextbike.net/maps/gbfs/v2/nextbike_dx/gbfs.json";

	/// <summary>Free e-bikes of Lime in Dresden, as GBFS discovery names them (the v2 partner feed).</summary>
	public const string LimeGbfsUrl = "https://data.lime.bike/api/partners/v2/gbfs/dresden/gbfs";

	/// <summary>BRouter: the public routing service that plans the bike track to the boarding stop.</summary>
	public const string BrouterUrl = "https://brouter.de/brouter";

	/// <summary>The VVO's public journey planner server (MENTZ EFA, rapidJSON): walking directions.</summary>
	public const string VvoEfaUrl = "https://efa.vvo-online.de/std3/XML_TRIP_REQUEST2";

	/// <summary>The same server: what lies around a position (the platforms, tracks and piers of a stop).</summary>
	public const string VvoEfaCoordUrl = "https://efa.vvo-online.de/std3/XML_COORD_REQUEST";

	/// <summary>
	/// Revisions the app keeps itself. Changing how the app reads or writes the interface means raising it here and
	/// adding a line to the history below.
	/// </summary>
	public static class Revision
	{
		// History: r1 = first schema of the interface list (October 2026). Map bridge r2 = the page's diagnostics (log: messages), r3 = the page loads MapLibre only after its own check and reports unsupported:reason, r4 = the page waits for the app (boot, ddBoot start with engine carto|leaflet and force), r5 = per-layer sends (ddMapCall layer/layers with a layer id, the overlay command is gone), polygon payloads (tariff zones) and the reserved marker kinds parking and bike of the Tier 2 city layers. Carto r2 = raster tiles for the Leaflet engine (OpenStreetMap tiles first, CARTO raster as fallback). Plan bridge r1 = the plan page's own protocol (ddPlanCall and its messages, the /_plan/ tile addresses). Gbfs r2 = Lime's dockless feed read (free_bike_status and vehicle_types of the v2 partner feed). Plan bridge r2 = the zone plan's stops and marks (the stops and mark commands, the pin and unpin messages). VvoWebApi r2 = a trip answer's named ticket list is read (Tickets with Name, Price and the fare zone texts, beyond the two route prices), on-demand runs are recognised by their mot type (Alita, HailedSharedTaxi) and their booking contact (BookingLink) is carried on the leg. Map bridge r6 = offline city tiles: the Leaflet engine asks for a cached tile after a network tile fails (raw message tile:{z}/{x}/{y}), the app answers ddMapCall('tile', {z, x, y, data}) with a data: URL or a miss, and the init carries the note label for serving from the cache (labels.offlineTile). VvoWebApi r3 = route changes are always asked with shortterm=true (it means "include short-term changes"); short-term changes are told apart by comparing with the shortterm=false list. Brouter r1 = the GeoJSON track answer of the bike feeder (track-length, filtered ascend, total-time, the [lon, lat, elevation] coordinates). Map bridge r7 = the vector engine on Android is a native map (MapLibre Native) that speaks the same commands and messages; ddBoot start carries log (the page posts log: lines only while the app logs), init carries log and the zoomIn/zoomOut labels, and on Android offline (the city tile folder) and agent (the User-Agent); the native map adds the raw message drawn (first rendered frame). Carto r3 = the key is optional: without one, or once CARTO refused it, the vector map draws the key-less OpenFreeMap style instead (openfreemap r1, positron, recoloured like CARTO's). VvoEfa r1 = the footpath-only journey of a coordinate-to-coordinate trip request (pathDescriptions: turnDirection, name, distance). VvoEfa r2 = the walk's duration (seconds) and the kind of way (properties INDOOR_TYPE/OUTDOOR_TYPE: stairs, platforms) are read; walks between two platforms of one stop are asked too. VvoEfa r3 = the first part's compass direction (skyDirection) is read, a kind of way may be a list, crossings with traffic lights and platforms named after their stop are told from streets. VvoEfa r4 = the walk's exact path is asked for (genC=1: coords, fromCoordsIndex/toCoordsIndex of each part) and the passenger's pace is sent (changeSpeed, a percentage of the normal time). VvoEfa r5 = the stop points around a stop (XML_COORD_REQUEST, BUS_POINT: IDENTIFIER, STOP_POINT_CHARACTERISTICS, STOP_GLOBAL_ID and their coordinates) are read for the map. Map bridge r8 = the marker kind platform, point: is said for every tap on the bare map (not only in pick mode), focus finds the markers of layers too. Map bridge r9 = the marker kind estimate (a vehicle placed by its times), and a set without lines keeps the lines that are drawn. Map bridge r10 and plan bridge r3 = the theme says whether to animate (motion). VvoWebApi r4 = a search through a stop never allows alternative stops, and of the named tickets only one is the single and one the day ticket. VvoWebApi r5 = a stop of a trip answer whose name begins with Dresden has Dresden as its place. VvoWebApi r6 = a zone of map/polygons may have several outlines one after the other, and a position may lie in several zones. Map bridge r11 = polygons of a layer have rings (flat rows of 1/100000 degrees, each point as its distance from the one before) and no outline; the lines between them come once, as borders (color, solid, dashed). VvoWebApi r7 = long-distance trains are told from regional ones by their name, r8 = Dresden's map stops get the id of the search, unreadable dates are left out, r9 = so do the map stops of the Saxon districts around. Map bridge r12 = init says online and offline (the folder of the kept city map), online repeats both when the network changes, labels brings the words in another language, file:path and file replace tile (the page reads the kept vector map). OpenFreeMap r2 = its style, letters, pictures and tiles are kept as the city map. Gbfs r3 = the rental link for iOS is read too.
		public const int VvoWebApi = 9;
		public const int Schutzengel = 1;
		public const int Tlms = 1;
		public const int OpenData = 2;
		public const int Carto = 3;
		public const int MapBridge = 12;
		public const int OpenFreeMap = 2;
		public const int PlanBridge = 3;
		public const int OsmTiles = 1;
		public const int DvbNetworkMap = 2;
		public const int VvoPur = 1;
		public const int Gbfs = 3;
		public const int Brouter = 1;
		public const int VvoEfa = 5;
		public const int WidgetData = 2;
		public const int WidgetCardWin = 3;
	}

	/// <summary>Interfaces that exist in the core library; the app adds its own (see <c>AppInterfaces</c>).</summary>
	public static IReadOnlyList<InterfaceSchema> Core { get; } =
	[
		new("vvo-webapi", InterfaceKind.External, "VVO WebAPI", R(Revision.VvoWebApi), VvoWebApiUrl,
			"unversioned by the provider; DTOs in VvoJsonContext, mapping in Providers/Vvo"),
		new("trias", InterfaceKind.External, "TRIAS (VDV 431-2)", "1.4", TriasUrl,
			"requests are written for 1.4 and step down to 1.3, 1.2, 1.1 when the server rejects them"),
		new("schutzengel", InterfaceKind.External, "DVB Schutzengel", R(Revision.Schutzengel), SchutzengelUrl,
			"followed journeys; the service numbers its own data (data_version)"),
		new("tlms", InterfaceKind.External, "TLMS live positions", R(Revision.Tlms), TlmsUrl,
			"WebSocket, JSON objects, filter sent after connecting"),
		new("opendata-dresden", InterfaceKind.External, "Open data Dresden",
			R(Revision.OpenData), OpenDataUrl, "OGC API Features: stop accessibility and service points"),
		new(
			"carto", InterfaceKind.External, "CARTO basemap styles",
			R(Revision.Carto), CartoUrl,
			"vector styles with the user's key (MapLibre, recoloured by layer role: wwwroot/index.html, natively on Android in Platforms/Android/NativeMap) and raster tiles (Leaflet fallback source, key if set)"),
		new(
			"openfreemap", InterfaceKind.External, "OpenFreeMap basemap style",
			R(Revision.OpenFreeMap), OpenFreeMapUrl,
			"the vector map's key-less basemap (positron for both themes, recoloured like CARTO's); used when no CARTO key is set or CARTO refused it, and kept on the device as the city map"),
		new(
			"osm-tiles", InterfaceKind.External, "OpenStreetMap raster tiles",
			R(Revision.OsmTiles), OsmTileUrl,
			"Leaflet engine, first source; dark mode inverts the picture by CSS; replaced by CARTO raster when it delivers no tile"),
		new(
			"dvb-networkmap", InterfaceKind.External, "DVB Liniennetzplan page",
			R(Revision.DvbNetworkMap), DvbNetworkMapUrl,
			"the page is read as a catalog of plans: standard dvb_lnp_n_st_n, night GuteNachtLinien gnl_n_pip, the barrier-free line network plan (PDF only) and the MOBI city map; the plans are DVB's, downloaded on demand and credited, never bundled"),
		new(
			"vvo-pur", InterfaceKind.External, "VVO park & ride occupancy",
			R(Revision.VvoPur), VvoPurUrl,
			"open-data file of about 56 sites with live free counts (one observed sample, field list unverified); the per-space sensor block is only read for sites without a count of their own"),
		new(
			"gbfs", InterfaceKind.External, "Shared bikes (GBFS)",
			R(Revision.Gbfs), GbfsUrl,
			"GBFS 2.x, discovery-first; station_information cached an hour, station_status at most a minute (the feed's ttl when smaller); Lime dockless: free_bike_status and vehicle_types of the v2 partner feed (data.lime.bike)"),
		new(
			"brouter", InterfaceKind.External, "BRouter bike routes",
			R(Revision.Brouter), BrouterUrl,
			"one GET with lonlats (lon first, pipe-separated), profile trekking; the GeoJSON track answer is read for track-length, filtered ascend and total-time, and for the [lon, lat, elevation] coordinates (the path and the hills of the feeder leg)"),
		new(
			"vvo-efa", InterfaceKind.External, "VVO EFA walks and platforms",
			R(Revision.VvoEfa), VvoEfaUrl,
			"one GET from coordinate to coordinate (rapidJSON, no key); only the journey that is nothing but a footpath is read, for its pathDescriptions; one GET around a stop (XML_COORD_REQUEST) for the places of its platforms"),
		new("storage-lists", InterfaceKind.Internal, "Stored lists (places, routes)",
			Number(StoredJson.CurrentVersion), string.Empty,
			"versioned envelope; unreadable entries are skipped one by one; routes may carry their stopovers (Via, optional)"),
		new(
			"map-bridge", InterfaceKind.Internal, "Map page messages",
			R(Revision.MapBridge), string.Empty,
			"ddMapCall(command, json) or ddMapCall('layer', id, json) for the layer/layers commands, and the raw messages boot, ready, layers, open, tap, view, point, error, auto, log, unsupported, tile, drawn (native map only); the tile answer carries a data: URL of the cached city tile or a miss"),
		new(
			"plan-bridge", InterfaceKind.Internal, "Plan page messages",
			R(Revision.PlanBridge), string.Empty,
			"ddPlanCall(command, json) for init (theme and the plan's geometry), theme, zoom, fit, clear, stops and mark, the raw messages ready, shown, failed, zoom, pin, unpin, error, and the tile addresses /_plan/{key}/{level}/{x}/{y}?r={ratio} and /_plan/{key}/image, answered no-store (an empty tile is retried by the page)"),
		new(
			"widget-data", InterfaceKind.Internal, "Widget settings and snapshot",
			R(Revision.WidgetData), string.Empty,
			"WidgetConfig and WidgetSnapshot as JSON in the preferences (Android) or the application data settings (Windows); the formats are the same"),
		new(
			"widget-card-win", InterfaceKind.Internal, "Windows widget cards",
			R(Revision.WidgetCardWin), string.Empty,
			"the Adaptive Card (1.6) of a Windows widget, built for the size the board reports: the header overridden with the stop or route, literal rows (like the docs' weather example) with drawn line chips (data-URI images), the host's semantic colours for the statuses, refresh and open actions (select action open) and a set-up card"),
		new(
			"contract", InterfaceKind.Contract, "External contract (links, intents, protocol launches)",
			Number(ContractVersion.Current) + " (oldest answered: " + Number(ContractVersion.Oldest) + ")",
			ContractVersion.Scheme + "://",
			"commands, parameters and reply keys; Android action " + ContractVersion.AndroidAction),
		new("contract-journey", InterfaceKind.Contract, "Journey in a pick reply",
			Number(JourneyPayload.SchemaVersion), string.Empty,
			"the JSON document in the journey key of a pick reply")];

	/// <summary>One text block for a log header or a bug report.</summary>
	public static string Describe(IEnumerable<InterfaceSchema> schemas, string heading)
	{
		var text = new StringBuilder();
		text.Append(heading).Append('\n');

		foreach (IGrouping<InterfaceKind, InterfaceSchema> group in schemas.GroupBy(item => item.Kind).OrderBy(item => item.Key))
		{
			text.Append(Heading(group.Key)).Append('\n');

			foreach (InterfaceSchema item in group)
			{
				text.Append("  ").Append(item.Id).Append(' ').Append(item.Version);

				if (item.Endpoint.Length > 0)
				{
					text.Append("  ").Append(item.Endpoint);
				}

				text.Append('\n');
			}
		}

		return text.ToString().TrimEnd('\n');
	}

	public static string Heading(InterfaceKind kind) =>
		kind switch
		{
			InterfaceKind.External => "External services",
			InterfaceKind.Internal => "Internal formats",
			_ => "Contract"
		};

	private static string R(int revision) => "r" + Number(revision);

	private static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);
}
