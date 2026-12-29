---
paths:
  - "DDjourneys.Core/Services/{Area,Estimated,Line,Leg,Vehicle}*.cs"
  - "DDjourneys.Core/Tracking/Live/RunTrack.cs"
  - "DDjourneys.Core/Models/{Run,Track,Live}*.cs"
  - "DDjourneys.Core/Providers/Tlms/**"
  - "DDjourneys/Pages/{Vehicles,Run}*"
  - "DDjourneys/Support/LiveVehicleLayer.cs"
---
# Live and estimated vehicles

- **Reported** positions come from TLMS (volunteers, radio telegrams) through one shared session (`VehicleStreamHub`). At most 90 s old they always win.
- **Estimated** ones are placed by their times (`RunTrack`, pure): hollow marker, said to be estimated. The last reported offset fades over 10 minutes; a correction makes a vehicle wait, never drive backwards.
- Users: a followed run, whole lines (`LineEstimates`, at most 5), the map's layer while TLMS is silent (`AreaEstimates`, VVO, from zoom 14). Requests come from the page's tick only.

## Finding a run
- `LegRunResolver`: the departure at the boarding stop (same line, planned time within 90 s); a ride under way through the **arrival** board of its last stop. On an arrival row `Direction` is the origin.
- Row id, origin and end name a pattern, not a run: short and long runs share row id and origin. A run is named by origin and planned start.
- Vehicles go on without a wait into their next journey: `RunCourse.Isolate` takes the board row and cuts at the stop its destination names, else at the turn. Going straight on past the same stop is no turn.
- `dm/trip` answers some arrivals with a single stop: the departure with the same row id from the origin tells the way.
- An end that lists nothing of its line (last stop in the depot) hands over to the stop beside it. Buses are asked for on their own where many trams meet.
- A stop between two stops (red light, jam) cannot be known from public data.

- The ride page asks again once a minute while seen. After the departure it asks for the arrival at the end and takes only times over (`RunCourse.WithTimes`): the VVO has forgotten the departure by then.

## Own position
- "Show my position" is off by default, never asks for permission, and shows only while the ridden run's marker is missing or stale.
