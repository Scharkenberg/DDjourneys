---
paths:
  - "DDjourneys/Tracking/**"
  - "DDjourneys.Core/Tracking/**"
  - "DDjourneys/Pages/{Tracked,Course}*"
  - "DDjourneys/Support/{Followed,JourneyFollowing,Tracked}*.cs"
  - "DDjourneys/Platforms/**/LiveJourney/**"
---
# Followed journeys (Schutzengel)

The DVB's journey tracking service, reached like its web client. It is the app's special strength. iOS specifics: `ios.md`.

## Service
- It follows vehicles only: walks at both ends are kept on the device (`FollowedWalks`), so a journey starts when the walking starts. `FollowedEndpoints` keeps the ends, the stopovers ahead and the goal; `FollowedRides` the rides.
- `JourneyFollowing` is the one path to follow and stop. A joined journey is one plan per part, all of them or none.
- Journeys never vanish because of one bad answer: a missing plan is asked for directly and needs three lists and ten minutes; the account is replaced only after ten minutes of refusals (a new one loses every plan).
- Pause, resume and stop take effect at once; what the service has not heard yet is kept (`Unsent`) and sent with a later round.
- Its own 20 s limit is a `TimeoutException`, not a cancellation (that once ended the loop for good). `notifications` answers 404 when there are none.
- Requests carry `trip_id`, `data_version` and `notification_count` in the query as well.
- Repeating journeys: at most five. A refusal comes as HTTP 400 with the reason as body.
- "change" in its notices means before a change (get off, interchange): silent. Sound is for problems, the start and getting off.

- Not verified against the service: repeating journeys from an anonymous account, leg numbers of plans with walks. A log of a real one decides.

## Rhythm and power
- Out of sight the tracker recomputes only when a moment of a journey has come (`FindMoments`) and asks every 3 minutes mid-ride, every minute around moments, at risk and while shown, 5 minutes when saving power or while only waiting. **Something new that moves with the clock while hidden must be added to `FindMoments`.**
- `PollAsync` for pages, `RefreshAsync` for a person's pull and the first pass.
- Journeys that are over are remembered (`Over`) and neither loaded nor listed after a start until `RefreshAsync` was called: only the page of the followed journeys may call it.
- Android and Windows use no location for following. Never ask for "Always".
- Where the system wakes the app (`ITrackingRuntime.CanWake`: Android) it runs only from 30 minutes before a journey, else from 2 hours.

## What is shown
- The live content changes only with what the traveller has to do next. **Never put a value that moves with the clock or the stop count into `LiveJourneyContent`** (each change posts the notification anew); the countdown is the system's.
- A delay is named with what it belongs to: the next vehicle's behind its time, the journey's with its arrival.
- **Alerts with a known moment (start, get off) are handed to the system ahead on every platform** (`PlanAlerts`, `ILiveJourneySurface.Plan`): they come while the app is suspended or closed. What was given is kept on the device per trip and part, so nothing rings twice; a moment that has passed counts as given.
- What the tracker shows goes out in the order it was computed (`_presentable`).
- A tight change and a missed one ring once each, and not when the service's own notice names the same stop.
- Before the start content and alert say the first step.
- A ride that has begun is not taken back for a delay under a minute.
- Nobody boards a vehicle that left a minute or more before they arrive (`LastReached`), unless the change is ensured: the journey stands at that change, missed, and never "arrives".
- A repeating journey between two trips is planned, but not awaited: nothing runs for it.
- The get-off alarm is gated on the stage riding, not on the phase (at risk is exactly when it matters).
- "Find alternatives" starts where the ride under way ends and goes through the stopovers still ahead to the goal of the whole journey.
- "Stay on" is said only when the run's own stop list serves the goal after the change; ids decide, names only without ids.
- The followed journeys' cards are merged in place: a new displayed property goes into `TrackedRow.Signature`.
- With the service's walk time unknown the chip shows the icon alone (its episode may hold the whole wait).
