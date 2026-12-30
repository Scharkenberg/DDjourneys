---
paths:
  - "DDjourneys/Platforms/Android/**"
---
# Android

Navigation and folds: `shell-panes.md`. Native map: `maps.md`. Widgets: `widgets.md`.

- **Release runs R8**, which removes every class that only a manifest names. Keep rules go into `ProGuard.cfg` (all of `androidx`, MapLibre and our Java are kept whole). `AndroidLinkTool=r8` is Release only: an untrimmed Debug build dies with it. Full composite ReadyToRun on purpose (fast first opening beats 7 MB). `TrimMode=full` is not worth it.
- **Native AOT** is what every Release build is (owner, 2026-12-30), a plain build and a deploy as well as a publish. Microsoft calls it experimental on Android (XA1040, silenced). It needs the NDK; back to CoreCLR with `-p:PublishAot=false`. Debug stays CoreCLR. Emulator with Android 17, 2026-12-30, 20 cold starts of each in two rounds: medians 0.63 and 0.84 s (39 of 40 under 1 s) instead of 0.89 and 1.33 s (13 of 40), 35 MB instead of 40. Always measure the Settings app in turn with it (0.41 to 0.63 s): the emulator itself varies that much, and after a long run it swaps, so restart it. Measure with `-gpu host`: without it the emulator draws in software and every start takes about 0.6 s more. About 0.14 s of a start is the graphics driver compiling shaders, one per kind of shape in the first picture; widgets, watched lines, alerts, the followed journey (also with the app closed), a restart, network map, PDF, simple map and location worked. Three trim warnings come from packages (ProjNET, CommunityToolkit.Maui). A `[Service(Name = …)]` or receiver of our own needs `[Register]` there (dotnet/android 13143).
- `.java` files are listed one by one in the project (single projects have no default item); MapLibre is `Bind="false"`, its Java dependencies are direct NuGet references.
- **Material 3**: entries and date fields are built by MAUI's second handler family (`EntryHandler2` ...), and only its mappings run (`NativeStyling`). Material puts its outline back later: cleared again on attach, on the field's own layout changes and on resume, never by walking the window.
- Date and time fields, caret and handles, the tab bar's pill (`PaletteShellHandler`, in the same pass as MAUI's reset, never posted) wear the palette.
- The tab names wear the app's font (`PaletteShellHandler.Letter`): Material takes its own from a style no property reaches.
- The tab bar is 44 high with the names beside the icons in a low window (under 600 high, at least 640 wide per text size), Material's own form for that; `MainActivity` tells it when the window changes. The bar and the row of items inside it each keep a minimum height of their own, and MAUI keeps a fixed 80 free under the pages as a margin (`LeaveRoom`).
- A `CollectionView` puts its item spacing between header, items and footer here, on Windows and iOS only between items (`Nudge.AboveList`, `BelowList`); above the header there is none anywhere.
- Shell animations: page changes are cut to nothing by our own `Resources/anim/*.xml` of the library's names; tab changes by `QuietShellItemHandler`, which also drops focus and keyboard of the tab that is left. Lists have no item animator (`NativeStyling`).
- **Keyboard**: `AdjustNothing` with `SafeAreaEdges.All` on the frame of the page typed on (Android 11 on; older ones resize), without the keyboard on every other: the pages of all tabs stay in the window and each keyboard laid them all out again (`FramedPage.AvoidKeyboard`). Every other pair leaves a gap or hides the end of a list.
- **First frame**: MAUI gives a view without a size no system bar insets; `FirstFrame` sets them before the first measure, else a new page jumps down.
- **Sideways `ScrollView`**: nested scrolling is off (else the page sticks) and its ends fade; it keeps taps from its parent, so rows forward them (`StopNameView.Tapped`).
- Splash: `drawable-v31/dd_splash_icon` without a fixed size or an icon background (HyperOS paints an opaque square and cuts a fixed size).
- MAUI reads the display's density once per process (`ContextExtensions.s_displayDensity`): changed while the app runs (display size setting, a foldable whose screens differ), the app keeps its old scale until it is started again. Left so on purpose: building everything anew would lose the open journey.
- Keyboard, dock and colour mode changes do not recreate the activity. Static subscriptions of an activity end through `LifecycleEnd`.
- Press feedback is a native ripple on touch-down (`PressFeedback`), the pressed state shows while the next page is built.
- `PdfRenderer` is not thread-safe: one open page, under a lock.
- Live notification: `ApplyCountdown` for every version (from 16 on the status chip shows it); quiet channel for gentle alerts, alarm channel for the others.
- Planned alerts and the wake-up before a journey are one exact alarm (`JourneyAlarms`; `USE_EXACT_ALARM`), set again after a restart and an update. The foreground service runs only around a journey.
- `StopForeground`/`StopSelf` before the service has called `StartForeground` ends the app: a stop waits for the start. A boot broadcast may not start a data-sync service, an exact alarm may.
- Notification permission is asked for by following a journey; without it nothing is posted and nothing breaks.
