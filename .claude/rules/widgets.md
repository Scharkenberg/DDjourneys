---
paths:
  - "DDjourneys.Core/Widgets/**"
  - "DDjourneys/Support/Widgets/**"
  - "DDjourneys/Platforms/Android/Widgets/**"
  - "DDjourneys/Platforms/Windows/Widgets/**"
  - "DDjourneys/Platforms/Android/Resources/{layout,xml}/**"
  - "DDjourneys/Pages/WidgetSetup*"
---
# Widgets on Android and Windows (iOS: `ios.md`)

- Shared: `WidgetConfig` per widget, `WidgetLoader` (under the widget's own provider), `WidgetSnapshot` with absolute times, kept so that a resize needs no network. `WidgetSnapshots.JourneyFacts` words the second line everywhere.
- A widget or notification start builds no UI and does not count as a start (`App.StartUi` runs with the first window).

## Android
- `WidgetLayout.For` decides rows and detail from size and font scale; spare height is spread over the rows (`widget_row.xml`, one nested `RemoteViews` each). System updates every 30 minutes at best; a tap refreshes. 8 s per fetch.
- Location is the last known one unless "all the time" is granted; older than 6 hours it does not count, older than 20 minutes the title names its time.
- After the first departure has left a non-waking alarm draws the kept rows again (at most every 5 minutes, no network).
- The settings screen is native views: alias types that clash with MAUI's usings (`Button`, `View` ...).

## Windows
- COM class with its **own** `com:ExeServer` without arguments: sharing the notification server's never activated. The class object is registered in the `App` constructor. One provider instance serves all widgets.
- The set-up page saves by itself once a widget is complete; there is no way to pin from the app.
- Cards (`WidgetCard`, Adaptive Card 1.6) are filled for the reported size (2, 6, 10 rows), redrawn every minute from kept rows while the board shows them, fetched when rows run out or are 30 minutes old; closed, nothing runs and nothing is fetched. Tap refreshes, the footer's link opens the app. Line chips are drawn images with colours written there (no UI resources in a widget start).
- When a widget cannot be added: Settings > Windows widgets > "Copy the report".
- Manifest paths have one backslash; preview pictures are 300 x 304.
