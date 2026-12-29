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
/// <param name="Version">
/// For an interface with an official version (TRIAS, the contract) that version. For the others the app's own
/// revision of how it reads and writes the interface, <c>r1</c>, <c>r2</c>, ...
/// </param>
/// <param name="Endpoint">Where it is, if anywhere.</param>
public sealed record InterfaceSchema(string Id, InterfaceKind Kind, string Version, string Endpoint = "");

/// <summary>
/// Every interface the app depends on, with its version: shown under Settings, Developer options, and written to the
/// log file when logging starts, so that a changed answer, stored format or contract can be told apart from a plain bug.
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

	/// <summary>Revisions the app keeps itself: raised with every change to how the app reads or writes the interface.</summary>
	public static class Revision
	{
		public const int VvoWebApi = 11;
		public const int Schutzengel = 1;
		public const int Tlms = 1;
		public const int OpenData = 2;
		public const int Carto = 3;
		public const int MapBridge = 12;
		public const int OpenFreeMap = 2;
		public const int PlanBridge = 3;
		public const int OsmTiles = 1;
		public const int DvbNetworkMap = 2;
		public const int VvoPur = 2;
		public const int Gbfs = 3;
		public const int Brouter = 1;
		public const int VvoEfa = 7;
		public const int WidgetData = 2;
		public const int WidgetCardWin = 3;
	}

	/// <summary>Interfaces that exist in the core library; the app adds its own (see <c>AppInterfaces</c>).</summary>
	public static IReadOnlyList<InterfaceSchema> Core { get; } =
	[
		new("vvo-webapi", InterfaceKind.External, R(Revision.VvoWebApi), VvoWebApiUrl),
		// Requests are written for 1.4 and step down to 1.3, 1.2, 1.1 when the server rejects them.
		new("trias", InterfaceKind.External, "1.4", TriasUrl),
		new("schutzengel", InterfaceKind.External, R(Revision.Schutzengel), SchutzengelUrl),
		new("tlms", InterfaceKind.External, R(Revision.Tlms), TlmsUrl),
		new("opendata-dresden", InterfaceKind.External, R(Revision.OpenData), OpenDataUrl),
		new("carto", InterfaceKind.External, R(Revision.Carto), CartoUrl),
		new("openfreemap", InterfaceKind.External, R(Revision.OpenFreeMap), OpenFreeMapUrl),
		new("osm-tiles", InterfaceKind.External, R(Revision.OsmTiles), OsmTileUrl),
		new("dvb-networkmap", InterfaceKind.External, R(Revision.DvbNetworkMap), DvbNetworkMapUrl),
		new("vvo-pur", InterfaceKind.External, R(Revision.VvoPur), VvoPurUrl),
		new("gbfs", InterfaceKind.External, R(Revision.Gbfs), GbfsUrl),
		new("brouter", InterfaceKind.External, R(Revision.Brouter), BrouterUrl),
		new("vvo-efa", InterfaceKind.External, R(Revision.VvoEfa), VvoEfaUrl),
		new("storage-lists", InterfaceKind.Internal, Number(StoredJson.CurrentVersion)),
		new("map-bridge", InterfaceKind.Internal, R(Revision.MapBridge)),
		new("plan-bridge", InterfaceKind.Internal, R(Revision.PlanBridge)),
		new("widget-data", InterfaceKind.Internal, R(Revision.WidgetData)),
		new("widget-card-win", InterfaceKind.Internal, R(Revision.WidgetCardWin)),
		new("contract", InterfaceKind.Contract,
			$"{Number(ContractVersion.Current)} (oldest answered: {Number(ContractVersion.Oldest)})", ContractVersion.Scheme + "://"),
		new("contract-journey", InterfaceKind.Contract, Number(JourneyPayload.SchemaVersion))];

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

	private static string Heading(InterfaceKind kind) =>
		kind switch
		{
			InterfaceKind.External => "External services",
			InterfaceKind.Internal => "Internal formats",
			_ => "Contract"
		};

	private static string R(int revision) => "r" + Number(revision);

	private static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);
}
