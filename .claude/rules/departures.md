---
paths:
  - "DDjourneys/Pages/{Departure,Disruption}*"
  - "DDjourneys/Support/{Watched,Board,LineCourse}*.cs"
  - "DDjourneys.Core/Services/{Board,Departure,Line,Nearby,Network}*.cs"
  - "DDjourneys.Core/Storage/{Board,Watched}*.cs"
  - "DDjourneys/Platforms/Android/Disruptions/**"
---
# Departures, disruptions, starred lines

## Departures
- Merged in place, 25 rows, times in fixed columns; rows count down by themselves (`DepartureRow.Tick`). A silent refresh is dropped while a fetch runs or one started within 15 s.
- The line filter works on the fetched board; with few rows left a longer board (60) follows quietly, and later passes ask for as many while lines are picked. A line's name is compared by `BoardFilter.LineKey`. Cancelled departures are hidden by default. A pick goes with the stop. The chip for all lines is always there: one that appears pushes the picked line away.
- Nearby previews and the nearby widget share one fetch (`NearbyBoards`): three stops at a time, a failed stop is empty.
- "Use my location" always sets the nearest stop, also over a chosen one. A position rougher than 1 km (`DeviceLocator.IsCoarse`) names no stop, here and in the planner; it only centres the map.
- What is shown from memory names its time by `Format.Stamp` (with the day when it is not today) and leaves out what has left.
- Kept boards (`BoardCache`, a file: Windows settings hold a few KB only): the last 30 now-boards, unfiltered only. Shown at once while the first answer is on its way and when a fetch fails, never over rows on screen.
- Once the stop has scrolled away the page header names it. In a low window (`Narrow.WhenLow`) it always does: search, position, map and share stand in the title row, and "Now…" opens date and time. In the small part of a split screen (`Narrow.WhenTiny`) the row of lines goes too.
- Line search in the place search knows only lines a board or stop has shown (`LineIndex`, memory only). Arrival boards are kept out of it.

## The past
- The VVO WebAPI cannot show the past: it answers with the board of now ("time was expired"). `PastBoardAsync` asks TRIAS instead, which names the district the VVO id lacks. Timetable times only. Nothing found is an empty board, never the board of now.

## Disruptions
- The VVO's route changes name lines, periods and free text, no stops and no path: no diversion is ever drawn or guessed. The stops a run does not serve come from the run itself.
- `shortterm` in the request means "include short-term changes"; the `Type` field does not tell them apart, so what is missing without the flag is short-term.
- Messages that read the same (title, text, period, lines) are shown once.
- A general notice that names a line in its **title** counts for that line; its text is not read (it names the ones to take instead).
- What applies now comes first, then what is to come by its start. "+N" unfolds in place and is folded again when the page is left.
- Reached from the planner's icon with the number of affected starred lines, nowhere else.

## Starred lines (`WatchedLines`)
- Per provider. The first sight of a line is a baseline, never news. Changes are told by a fingerprint of ids and stamps, not of order.
- Only a check that tells the passenger (Android worker, iOS task) stores a changed line's new state; the planner's check for the badge leaves it.
- Android asks for the notification permission with the first star.
- The lines of a followed journey have a state of their own in memory: sharing one would swallow the news of the starred ones.
- Android checks every 15 minutes (WorkManager, only while something is starred), iOS when the system allows, Windows when the planner opens.
