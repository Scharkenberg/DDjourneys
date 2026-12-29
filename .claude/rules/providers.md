---
paths:
  - "DDjourneys.Core/Providers/**"
  - "DDjourneys.Core/Api/**"
  - "DDjourneys.Core/Storage/**"
  - "DDjourneys.Core/Services/{Provider,Location,StopArea,StopPlatforms}*.cs"
  - "DDjourneys/Support/{PlaceStore,AppSettings,FareLinks}.cs"
---
# Providers and requests

- Whatever touches a provider's ids is stored per provider: VVO has the original keys, the others `<key>@<provider id>`. Everything bound to it is dropped on `ProviderRegistry.SelectionChanged`. Widgets keep their own provider (`ProviderRegistry.Override`).
- A control the chosen provider ignores is hidden (`ProviderCapabilities`).
- Settings are read from a copy in memory: never write an `AppSettings` key through `Preferences`.
- Text that can grow (lists, snapshots, tracking state) goes through `LongText`: a Windows setting holds 8 KB, more than that is refused.

## Requests (`ApiClient`)
- Every request names the app (`ApiClient.UserAgent`), never anything about the user. The VVO answers it like any other client.
- One handler, pooled. The VVO never compresses and drops idle connections after 60 s.
- A transient status is retried as an answer, never thrown and caught; a wait that does not fit into the time left is not begun. `ApiException.IsUnreachable`: no answer at all, so no other form of the request is tried. `ResponseHeadersRead` takes the body out of the client's time limit: give it its own.
- Big answers are kept: zone outlines on disk for a week, the park and ride file is revalidated (`GetRevalidatedAsync`), route changes shared for two minutes. Failures and empty answers are never cached.

## VVO WebAPI
- `Mot.Type == "Footpath"` is a transfer without stops, `StayForConnection` an ensured connection (no change), `Mobility*` accessibility. Walk-only answers have transfers alone: the mapper builds the walk.
- `dm/trip`: gives a departure only for the stop it is asked at, forgets it once gone, but finds the run by its **arrival** at the last stop. `mapdata` is 40 % of the answer: only `GetRunDetailAsync` asks for it. It names no places. It answers with the **earliest planned** run of the row id still to come: one listed hours late hides all others, whatever the time or stop (2026-12-29). The run page then asks TRIAS (`DepartureService.FindElsewhereAsync`).
- `map/pins`: stop pins carry a DHID (`de:14612:243`), other answers a number (`33000243`) for the same stop. `VvoZonePlans.OneId` turns a three-part one of the districts 14612, 14625, 14627 and 14628 into the number (12 stops compared), `ProviderKey` compares by it. It fails in Brandenburg and for a fourth part (`de:14627:4025:1` is `9008790`).
- Partial routes have platform coordinates (GK4), the searched place a centre: `MapScenes.Terminal` prefers the leg's.
- A free point is `coord:<GK4 easting>:<6160000 - northing>:NAV4:<name>` (`PointAt`): the route starts exactly there. No colon in the name. Past about 400 m from a road the VVO refuses it.
- The way from a place that is no stop to the road is the straight first (or last) piece of the walk's line and is **not** in the VVO's minutes (17 to 359 m measured, addresses too): `VvoTransferMapper.OffRoad` adds it. A coordinate lookup answers with the point on the road, so `ResolveAddressAsync` takes only its name.
- Walking speeds measured against Normal (4 km/h): VerySlow 1.5, Slow 1.4, Fast 0.8 times as long (`JourneyFeasibility.PaceFactor`, the one table for VVO, EFA and TRIAS). `VeryFast` is 15 km/h there, so Fast is sent instead.
- Boards want ISO UTC with Z; an unreadable time is answered with now.
- A stop without departures (a depot) answers "no serving lines found" as an error.
- The route of a search stays attached to its journey for ten minutes; following does not search again.
- Neighbours are in every answer of the EFA's `XML_COORD_REQUEST` (`StopPlatforms`): the stop's own id decides; 91-99 are replacement stops, `IDENTIFIER` is the number.

## TRIAS (VDV 431-2)
- Written for 1.4 and stepped down to 1.1 per kind of request; the working version is kept and 1.4 tried again once a day. The VVO's server takes 1.2. An empty board is an internal error there (-100) and "nothing found" (-4030) only in 1.1: only a version that brought results is kept. Time-outs never step down, nor do errors about what was asked (`IsUnderstood`).
- Parameters are an XSD sequence: keep the order in `TriasRequests`. `InterchangeLimit` must be positive, so "no changes" is filtered here.
- A place search is never empty: nonsense comes back as far-away stops with a probability under 0.2 (real ones had 0.48 and more, four searches). No cut-off is built on so few.
- Line data sits in `ServiceSection`. Stops are told apart by the first three parts of the DHID. Only the connection modes of an `InterchangeLeg` are ensured; no change is flagged as endangered (`IsGuaranteed` means "not flagged").
- Calls carry no coordinates and no course id. `LegStart`/`LegEnd` of a transfer are the reference itself.
- Stops of an area: circle up to 2000 m, else position queries on a fixed lattice.
