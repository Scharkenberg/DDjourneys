---
paths:
  - "DDjourneys.Core/Models/Journey*.cs"
  - "DDjourneys.Core/Services/{Journey,Via,Bike,Brouter,Leg,Walk}*.cs"
  - "DDjourneys/Pages/{Plan,Results,Journey,PlaceSearch}*"
  - "DDjourneys/Support/{Timeline,Journey,Stopover,Route}*.cs"
  - "DDjourneys/Controls/{JourneyCard,NoticeCard,SearchHeader,WhenPicker}*"
---
# Journeys: search, refresh, walks, timeline

## Search and paging
- Results show the provider's first answer at once (`SearchFirstAsync`), `TopUpAsync` fills up behind it. `SearchAsync` (filled) is for widgets.
- The VVO's continuation counts from the **searched** time, not from the journey passed in. Its answers count only when new and on the wanted side (`JourneyWindow.Beyond`), topped up by windows of the search.
- A search for "now" stays one: a refresh takes the time anew (`JourneyQuery.IsNow`). Earlier and later are added at their end of the list, and a refresh asks for them again: the search as it was, then what had been added on the other side of the asked time as a page of its own (ten at most on each side); what has left is dimmed.
- A known place answers above the provider's rows before the debounce. A place request once sent is not cancelled by the next key (that costs a new connection); only its debounce is.
- Input mode: opens on the choice of the start, every time, nothing assumed. The destination follows the choice in the same open search (`PanePage.NextQuestion`): the planner is never seen in between. A link or quick action wins.

## Stopovers (`ViaRouting`)
- No VVO interface takes more than one via. One stopover: the provider is asked with it and only journeys that really stop there long enough are kept. Several, none left, or a round trip: ordinary searches per section are joined (`Parts`, `Stays`).
- The stopover is **meant**, not a stop nearby: such searches go without alternative stops (the VVO otherwise takes one five minutes away and never gets there).
- Changing at a stopover without a stay is a change like any other and nothing says "stopover". Only a real stay (over a minute, or a walk around) cuts the timeline.
- Stopovers survive every new search: swapping a ride, finding alternatives, following. `ViaRouting.Keeps` is the one test.
- A joined journey has no PDF and no paging by the provider. It is said once per place that several searches were combined (`StopoverText`).

## Bike to the stop (`BikeFeeder`)
- Opt-in per provider, only from an address and without stopovers. BRouter tracks (volunteer server, cached) to the four nearest stops and the three nearest stations of the radius (by name: no provider says what calls there); the flattest among comparable rides, and the best station when that is none, then an ordinary search from each, merged, with the bike as a real first leg (`TransitMode.Bike`, not a ride). It is one journey, never `Parts`; whoever asks a provider about it takes the bike off and puts it back (`WithoutBike`, `InFront`). No track: the ordinary search with a marker notice.
- `JsonNode`'s indexer does not check bounds: `[0]` on an empty array throws.

## Refresh and swapping a ride
- A refresh asks only the journey's own rides (`JourneyRefresher`, one `dm/trip` each): at the boarding stop before the ride, at the alighting stop once under way. Unknown times keep what was known. A ride that cannot be asked falls back to the search. A refresh keeps unfolded stops and ways and the provider's data (`with` copies).
- An open journey page asks again quietly once a minute, from 45 min before the start to the end, and is rebuilt only for news. Without an answer for 3 min it says "As of". Never a search.
- Borrowed fares are kept by timetable identity, so a refresh does not ask for them again.
- Earlier/later on a ride: the provider first, counted only when the ride really moved; else direct connections between its stops, with the neighbours planned again when they no longer fit.

## Changes
- A change is endangered only by arithmetic once live times exist on either side; the provider's flag counts only without them. The walk is rounded up, what is left down. Never say it is less tight than it is.
- A known walk longer than the time there reads "1 min zu knapp" and stands alone; it offers the next ride (fetched on the tap). Platforms without a quoted walk are measured when the page shows.
- Every quoted walk already carries the chosen pace: never multiply it again.

## Walking directions (`WalkDirections`)
- The VVO's public EFA (`XML_TRIP_REQUEST2`, no key), coordinate to coordinate, for journeys of every provider. `itOptionsActive=1` **and** `trITMOTvalue100=60`, else a tram answers. German and English only. Never use MOBI's private instance.
- The service calls the first step straight ahead: it is told by the direction of travel of the vehicle one got off, else by the compass. A platform is named after its stop: read as "along the platform".
- The server leaves out corners of a few metres, so its words add up wrong: where there is a path, a turn is the angle between the path before and after it (`TurnBetween`).
- The path decides, not the words. The server's coordinate indexes lead one or two points too far where it dropped doubled points: `WaysOf` finds the ends that fit the lengths of the parts.
- A part named after stairs, lights or a zebra crossing only begins with them and then holds the whole way after it (487 m over a bridge are "lights"): `AddPart` cuts it into the landmark and the way.
- Folding: pieces that lead less than 15 m away go into the next step, the metres always add up, there is no highest number of steps. Stairs, lifts, crossings, zebras and tracks are never folded and show no metres. A piece that turns inside itself is cut there.
- Names are what a sign says: no kind of way ("Wirtschaftsweg"), stop, road number or Sorbian half; two streets in one part are joined with " / ". "Cross X" without lights only over a road with a number, or when the same street comes again at a right angle.
- Search options count: `imparedOptionsActive=1&noSolidStairs=1` avoids stairs, `wheelchair=1` is step-free. Without such a way the ordinary one is shown and says that it may have stairs. Escalators, inclines and `useProxFootSearch` change nothing there.
- No answer for more than half an hour at the pace asked for: from 1 km as the crow flies it is asked at double speed and the time reckoned back.
- It begins and ends on the road. An end more than 60 m off it gets a straight step of its own (`WalkWay.OffRoad`, joined with nothing), counted in metres and time; nearer, only the side is said (`OutOfHouse`, `Goal`).

## Timeline and journey page
- Three looks: a colour chip for a line (dashed for a walk; on a card the icon alone), plain text for facts, accent for what can be tapped. A destination follows its chip without an arrow, on every page.
- A ride has two lines, alike with and without stops: chip, destination, occupancy, vehicle pin; then stops and minutes, earlier, later.
- The time column holds times only. At a change the arrival stands right above the ring and the departure right below it (owner).
- Rails: dotted only for a walk between two stops or to an address; everything at one stop is solid in the colour of the vehicle boarded next (`TimelineRowFactory.RailOf`).
- A stop shows its city only where it differs from the one before; occupancy only where one boards or it changes.
- Notices of one leg are one card that folds as a whole. The searched places stand in `SearchHeader` (a result card names its own only where they differ), what one can do with the search or the page in the page's header, the actions of the journey in its overview card.
- The timeline shows six rows first, the rest 48 ms later. It is no `CollectionView` on purpose.
- A walk's chip may arrive late: what one taps never moves for it. The toggle stands first, the map at the edge under the pins.
- A dotted rail leaves out the dot a ring would cut (`Rail.Ring`); a solid one ends under the ring's line.
- A ride's direction that does not fit beside its chip stands below it (`RideLine`), never cut.
- Results and journey page: the first card starts at the same height. "Earlier" and "Later" stand at the right edge. In a pane without room for them beside the searched names (`Roomy`, `Narrow`) "Earlier" stands beside the caption, on both pages with the same row gap.
- On-demand rides (alita) are told by the mot type, not by the name, and are no rides (`IsRide`). Their booking card shows what the data carries, never an invented number or lead time.
