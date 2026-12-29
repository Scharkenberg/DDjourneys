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

## Requests (`ApiClient`)
- One handler, pooled. The VVO never compresses and drops idle connections after 60 s.
- A transient status is retried as an answer, never thrown and caught; a wait that does not fit into the time left is not begun. `ApiException.IsUnreachable`: no answer at all, so no other form of the request is tried. `ResponseHeadersRead` takes the body out of the client's time limit: give it its own.
- Big answers are kept: zone outlines on disk for a week, the park and ride file is revalidated (`GetRevalidatedAsync`), route changes shared for two minutes. Failures and empty answers are never cached.

## VVO WebAPI
- `Mot.Type == "Footpath"` is a transfer without stops, `StayForConnection` an ensured connection (no change), `Mobility*` accessibility. Walk-only answers have transfers alone: the mapper builds the walk.
- `dm/trip`: gives a departure only for the stop it is asked at, forgets it once gone, but finds the run by its **arrival** at the last stop. `mapdata` is 40 % of the answer: only `GetRunDetailAsync` asks for it. It names no places.
- `map/pins`: stop pins carry a DHID (`de:14612:243`), other answers a number (`33000243`) for the same stop. `VvoZonePlans.OneId` turns Dresden's into the number, `ProviderKey` compares by it; that the rule holds in the districts around is not proven.
- Partial routes have platform coordinates (GK4), the searched place a centre: `MapScenes.Terminal` prefers the leg's.
- Boards want ISO UTC with Z; an unreadable time is answered with now.
- A stop without departures (a depot) answers "no serving lines found" as an error.
- The route of a search stays attached to its journey for ten minutes; following does not search again.
- Neighbours are in every answer of the EFA's `XML_COORD_REQUEST` (`StopPlatforms`): the stop's own id decides; 91-99 are replacement stops, `IDENTIFIER` is the number.

## TRIAS (VDV 431-2)
- Written for 1.4 and stepped down to 1.1 per kind of request; the working version is kept and 1.4 tried again once a day. The VVO's server takes only 1.2. Time-outs never step down, nor do errors about what was asked (`IsUnderstood`).
- Parameters are an XSD sequence: keep the order in `TriasRequests`. `InterchangeLimit` must be positive, so "no changes" is filtered here.
- Line data sits in `ServiceSection`. Stops are told apart by the first three parts of the DHID. Only the connection modes of an `InterchangeLeg` are ensured; no change is flagged as endangered (`IsGuaranteed` means "not flagged").
- Calls carry no coordinates and no course id. `LegStart`/`LegEnd` of a transfer are the reference itself.
- Stops of an area: circle up to 2000 m, else position queries on a fixed lattice.
