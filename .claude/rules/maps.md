---
paths:
  - "DDjourneys/Resources/Raw/wwwroot/*.html"
  - "DDjourneys/Controls/{MapView,PlanView,NoticeView}.cs"
  - "DDjourneys/Pages/{MapPage,ZonePlanPage}*"
  - "DDjourneys/Support/{Map,City,NetworkMap,ZonePlan,Pdf,Plan,Image,Remote,WebBridge,Notice}*.cs"
  - "DDjourneys.Core/Mapping/**"
  - "DDjourneys/Platforms/Android/NativeMap/**"
---
# Maps, plans, notices

## Engines
- Setting "map engine": `carto` (vector) or `leaflet` (simple). Vector is **native** on Android (MapLibre Native through our Java in `NativeMap`), MapLibre GL in the web page on Windows and iOS. Leaflet is the web page everywhere.
- One protocol: `ddMapCall(command, id, json)` in, raw messages out. **A feature goes into every engine in the same step**: `index.html` (both engines) and `DdNativeMap.java`; a changed message raises `MapBridge`.
- The CARTO key is optional; without one, or refused, the vector map uses OpenFreeMap. Leaflet tries OpenStreetMap, then CARTO's raster.
- `online`, `labels` and `file` belong to the protocol: the network came or went, the words in a new language, a file of the kept city map (`file:path` asked, answered in base64; the native engine reads the folder itself).
- Every web view is an `IWebOwner`: when Android ends its renderer (`RescueWebViewClient`) or the page dies, `RestartWeb` builds it again and the owner sends everything anew. Whatever a page is told must therefore be kept in the control.
- Map services are told who asks: the app's name stands in the User-Agent (`ApiClient.UserAgent`, `WebBridge.NameApp`).
- Web messages arrive on a background thread: `Dispatcher.Dispatch` before touching a view.
- `MapSupport` (Android only, elsewhere the map has its own process): a marker around loading makes the next start treat an unfinished load as a crash and leave the map off until the user tries again.

## The page
- MapLibre GL is an ES module; the files are the `.mjs` ones renamed to `.js` (the web view has no type for `.mjs`), loaded through `new Function` so that the diagnostics script still parses on an old engine. On an update copy them under these names and drop the `sourceMappingURL` line.
- The page must never navigate: empty anchors are stopped in the capture phase. Leaflet's css loads after ours, so ours carries `.leaflet-container`.
- Colours that follow the theme are references (`MapScenes.ThemeRef(key)`, without `@`), resolved when sent.
- On a low map (under 560) the layer panel opens beside the buttons with the map's whole height, in both engines, and under 300 the four buttons stand two by two; its rows are 40 there, in two columns where the map is lower still and wide enough.
- MapLibre Native (Vulkan) takes on a new size only six frames after it and draws a map at rest once: `DdNativeMap.framesDue` asks for the others, else the map stays coarse until it is moved.
- Start's and end's names stand towards the middle of the map (`left`, set by `MapScene`), else the map's edge cuts them.
- A popup stands whole on the map (below its marker where there is no room above). While it, the layer panel or the sources are open (`over:`) the page's hint and location button give way.
- Fare zones have no blue: it read as water.
- One attribution control. A free strip under the map lets one swipe off it. Auto-fit ends with a manual move.

## Scenes and layers
- A layer is sent when it changes, **never per pan**; the engines cull. Unchanged static layers are told by reference, not by comparing JSON. A scene with the same `Lines` object leaves them out: keep the list, do not rebuild it per tick. Nothing that changes at every stop goes into a marker's text (it would close the popup).
- Stops load from zoom 13, for a wider circle than the view, and a view inside it asks nothing.
- Every change is a walk on the map; a dashed straight line only between different stops without a known path.
- The page remembers what its panel shows (`_switches`) and what it sent (`_zonesSent`, `StaticLayer`): another map page may have changed the settings. Coming back sends the difference, not everything. A fetch that ends after its layer was switched off sends nothing.
- A line's way is cut with `RunTrack.Cut` (stop after stop), not at the points nearest to its ends: lines use streets twice.
- A tapped stop is chosen, not opened: its platforms appear and a card at the foot (`ChooseAsync`). In pick mode a stop answers at once.
- The map opens at the device only within 100 km of the provider's city.
- `MapPage.UpdateVehicleStream` is the one rule for live vehicles: layer on, page and window seen.
- A web view is released through `WebBridge.Release`, a second after its requests are answered (Windows ends the app otherwise). It is not pooled.

## Fare zones (`ZoneMap`)
- The VVO's outlines are right: a zone may have several rings one after another, overlaps up to 2 km are border areas where both zones hold, the narrow strips are lines (Ortrand to Ruhland: trains only). Never clean them away.
- Borders are cut at junctions and simplified once for all zones that share them; drawn once, solid where a zone ends, dashed inside another.

## Plans (`PlanView`, `plan.html`)
- A plan is a picture in units; tiles are asked on the page's own origin (`/_plan/{key}/...`) and answered from `IPlanTiles` off the UI thread. The key carries the content's fingerprint. Empty answers must not be cached.
- PDFs are drawn one at a time in the whole app (PDFium is not thread-safe), newest request first. Raise `RenderVersion` when the drawing changes. Windows answers pixels in screen scale: the factor is **set** from the answer, never multiplied.
- `NetworkMapStore`: a saved plan stays until the new one is in, whatever its age; pages never download because a file is old. Weekly check on an unmetered network, download only when the file's name on the DVB page changed (the zone plan's address names no edition: monthly).
- The VVO sometimes answers no stops at all: the saved ones stay. Its "no such tile" holds for a week, not for good.
- The VVO's interactive plans answer 404 since December 2026: their PDFs stand in until the next start tries again.

## The offline city map (`CityTiles`, `CityTilesStore`)
- Source is OpenFreeMap (the owner's choice), for the vector map only. Its terms allow at most 3,000 tiles and 50 MB per download, four requests at a time, with a named User-Agent. OpenStreetMap's tile servers forbid prefetching and offline use.
- A fixed box around Dresden, zoom 5 to 14 (the source ends there; vector tiles stay sharp beyond it). Style, fonts, icons and tiles lie in one folder per edition; the kept style names them by `ddcity://city/`, which each engine resolves.
- Shown while there is no network, or when the network brings no map. The size before a download is an estimate (`BytesPerTile`).

## Notices
- `notice.html` cleans provider HTML by a whitelist. Links go through `NoticeLinks.OpenAsync`, which looks at what the address answers.
