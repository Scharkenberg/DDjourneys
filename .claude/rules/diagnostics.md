---
paths:
  - "DDjourneys.Core/Diagnostics/**"
  - "DDjourneys/Support/{Perf,UiDiagnostics,StartupGuard,AppVisibility,PageTeardown,PageTimer,UserError}.cs"
  - "DDjourneys/App.xaml.cs"
---
# Logs, performance, leaks

- Everything goes through `DiagnosticLog`, which writes only while "Log to file" is on (developer options); switching it off deletes the file. No debug output of its own. Keep `$"..."` at the call (nothing is built while off), never pass `Write` as a method group. New external calls log their exchange.
- Prefixes: `[Start]` stages of a start, `[Perf]` from touch to page, `[Motion]`, `[UI]` layout and fonts, `[Theme]`, `[Panes]`, `[Map]`, `[Map page]`, `[Plan]`, `[Network map]`, `[Stops]`, `[TRIAS]`, `[VVO]`, `[Fares]`, `[Via]`, `[Bike]`, `[Tracking]`, `[SCHUTZENGEL]`, `[Widgets]`, `[Contract vN]`. Android: `adb logcat -s DDjourneys`. A complaint about slowness is read from `[Perf]` first.
- `StartupGuard`: two unfinished starts in a row make a safe one (window position forgotten, quick actions skipped, tracking later). Little work on the first screen, the rest afterwards.
- `AppVisibility.IsShown` gates every periodic work of pages in a hidden window.

## Decided against
- Pooled web views (a view with native views cannot move), `CollectionView` for timeline, run and place search, sending vehicle moves instead of the scene, changing a shared pointer light brush in place.

## Leaks
- A page left several times must not stay in memory. Android: Debug build with `-p:AndroidEnableProfiler=true -p:DiagnosticAddress=127.0.0.1 -p:DiagnosticPort=9000 -p:DiagnosticSuspend=false -p:DiagnosticListenMode=connect`, then `dotnet-gcdump collect --dsrouter android`.
- Known causes: MAUI's timers, disposable transient services (DI keeps them), static events of activities (`LifecycleEnd`), pages under the top one when a stack is unwound at once (`PageTeardown.Sweep`).

## Exceptions
- A normal start and normal use throw nothing of ours. What remains is .NET's own (a server closing an idle connection, a cancelled request).
- A hang: break into the process and read the main thread's stack, no guessing.
- Judge smoothness on Release builds and real devices, not on an emulator.
- An unhandled exception is always written to `crash.txt` in the app data folder (`CrashNote`, the last run only), log or no log. iOS builds also deliver their symbols (`-symbols`) for the addresses in an `.ips`.
