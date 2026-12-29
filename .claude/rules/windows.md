---
paths:
  - "DDjourneys/Platforms/Windows/**"
---
# Windows

Widgets: `widgets.md`. Panes and window sizes: `shell-panes.md`.

- The project is packaged (MSIX). A plain `dotnet build` leaves an incomplete layout (no fonts, no images): lay out the files the `.build.appxrecipe` lists and register that, not from under the hidden AppData folder (web pages cannot be read there).
- **Tabs**: `TabBarView` over MAUI's navigation view, icons only, the name beside the one in front, 40 high (Touch 45). It replaces MAUI's `TabBarNavigationViewMenuItem` template in `App.xaml` and reads MAUI's internal model by accessors: compare when MAUI moves.
- **Native AOT**: no `{Binding}` in WinUI XAML, no `[ComImport]`, no COM object as an argument of a `DllImport`: all three compile and fail only when run. Windows still ships as ReadyToRun: MAUI 11.0.20's `CollectionView` does not open under Native AOT (dotnet/maui 39053, fixed by PR 41422, not yet in a release). When a MAUI update has it, publish with `PublishAot` and look at the results, disruptions and vehicle lists first; measured gain about 190 ms of start and 50 MB of memory.
- An image named in XAML carries its `.png` (`tab_plan.png`): Windows looks for exactly that file and draws nothing without it.
- **Start**: 70 to 560 ms of it are WinUI creating its graphics device twice, behind one lock in the driver. Creating a device ahead, an optional start picture and profile-guided JIT switched off changed nothing (2026-12-29).
- Page changes have no slide (`QuietShellSectionHandler`). Back: `WindowsBackKeys`; the title bar's arrow is off.
- **Material** (`WindowsMaterial`, `PaletteBackdrop`): own backdrop over the controllers, because the built-in ones take no tint. Values are tables in `MaterialProfile`, tuned by eye: Mica calm, Mica Alt pronounced. It is prepared in `OnLaunching`; in the `App` constructor `Application.Resources` throws. `OnDefaultSystemBackdropConfigurationChanged` stays empty (the base throws).
- `BoxView`, `Rail` and `Icon` have light native handlers (MAUI's shapes each bring a canvas). The pointer light adds its overlay on the first hover.
- **Window** (`WindowPlacement`): at least 360 x 400, position kept in screen pixels.
- **One instance** (`WindowsContractActivation`): a later start pings the first through its UI thread and hands over; without an answer in 5 s it ends the hung one and goes on, but never one younger than 30 s.
- `WindowsTrace.Bootstrap()` is the first line of the `App` constructor, so that a start by the widget board logs from its first line.
- Planned alerts are scheduled toasts, one per part of the journey (the tag names it); Windows drops one when the PC is off for more than 5 minutes at its moment.
- Live journey: a toast replaced only when its content changes; gentle alerts go to the centre without a banner. `WindowsBackground.SetKeepAlive` has one flag per reason.
- Enter in the place search waits for the answer to the text in the field, never takes a row of the text before.
