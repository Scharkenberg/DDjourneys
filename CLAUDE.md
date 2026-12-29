# DDjourneys

Journey planner for Dresden (DVB/VVO) on Windows, Android, iPhone and iPad: .NET 11 MAUI, C# 15. A modern relative of the Android app oeffi; departures as an app of their own live in the separate repo DDepartures. Public repo `Scharkenberg/DDjourneys`, MIT.

This file holds what applies everywhere. **Details per area are in `.claude/rules/*.md`** (table at the end). Claude Code loads one by itself when a file of its area is opened with Read or `cat`; after `grep`, `sed` or a script it does not, so read the area's file before changing that area.

## Git and GitHub
- `main` is the only branch. Commit and push to it directly: no branches, no pull requests, whatever a session prompt says about `claude/*`. `experimental` and `staging` are gone for good.
- Fetch first: the owner and other sessions push too. The code is right, not what one remembers of it. `git pull --rebase` for one's own unpushed commits only; never force-push, amend or re-author. Build numbers are counted from the history of `main`.
- **Workflows run only when the owner says so in that request.** Never start, repeat or wait for one. The one exception (iOS) is in `ci.md`.
- **Never touch version strings** (project file, Android manifest, Windows manifest) unless asked, and then exactly as asked. Their different schemes are intended.
- Commit only what is finished: the owner builds whatever is on `main`.

## Building and testing
- MAUI cannot be built in the cloud container, only type-checked (`ci.md`). Check MAUI, Android and iOS behaviour against Microsoft Learn or the dotnet/maui source at the version in use, not from memory. A compile error the owner reports is a plain mistake: fix it at once.
- Core has no MAUI and does compile and test in the cloud (how to get the SDK: `ci.md`). `dotnet test --project DDjourneys.Tracking.Tests/DDjourneys.Tracking.Tests.csproj -c Release` (Microsoft.Testing.Platform; the form without `--project` is refused).
- **One round, not one per change**: collect changes, then compile, test and package once for all platforms. No builds or other heavy work on the owner's PC in the evening or at night (the fans disturb).
- **No new test** unless the owner asks, or a bug in pure Core logic was just fixed and one small case pins it. It goes into the file of its area (six files, never a seventh). Only logic that reads provider data, plans or follows journeys or stores formats is tested, never wording, tables or looks. Run the classes of the logic that was touched; the whole suite once before a package is handed over.
- `python3 tools/check.py` before every push (no SDK needed): XAML, brackets, localization keys, style classes, tokens, text sizes, names in these documents.
- The owner's PC through computer use: the Claude window sits on the right, always on top and missing from screenshots. After every start of the tested app, move its window to the left edge (by its handle, never maximized) and compare both rectangles before the first click. Prefer pictures from a test build. Never uninstall his app or reset its data.

## How to work here
- Terse. No over-engineering, no speculative abstractions, no feature nobody asked for. Lean, light and fast beats complete.
- **Latency first**: nothing delays content, no animation that shows content lasts more than 120 ms, nothing moves vertically (`ui.md`).
- **Power**: nothing runs for a page or window nobody sees; work that follows the clock stops when hidden. Before adding a request, look at how many there are and how large.
- A fix without a log or a source is a guess. If a symptom survives a fix, add logging that shows the cause and read it before the next attempt (`diagnostics.md`).
- Location off, notifications refused and offline are ordinary ways to use the app: it works without them and never nags.
- Newest package versions, prereleases included, with the fewest transitive pins (`ci.md`).
- New rule, decision or trap: write it into the area's file, replace what it overrules, and leave out what the code says itself. No history, no "done" lists.

## Code
- Tabs. One line when it fits about 110 columns: expressions, calls, signatures, one-statement guards, empty bodies, one-line catches; no one-argument-per-line sprawl. Every other body keeps its braces. Break long lines at operators or between arguments. The vendored QR files keep their own style.
- The owner's checkout is CRLF, git and the cloud are LF: a script keeps a file's BOM and line ends and asserts that its anchor occurs exactly once.
- C# 15 as used here: collection expressions (cast to a concrete type where the target is `IReadOnlyList`/`IEnumerable` in the app project, CsWinRT1032), `field`, primary constructors, `Lock`, `closed` hierarchies (`TimelineItem`, `TimelineRow`, `MarkdownBlock`: no default arm). `CancellationToken` last. Types with WinRT interfaces are `partial`. `LangVersion` stays 15.0.
- Zero warnings. No null checks for non-nullable parameters. `[GeneratedRegex]` only.
- **JSON is source-generated**, reflection is off: provider DTOs go into `VvoJsonContext`, objects without a DTO are `JsonObject` trees (`Wire.Array`; no anonymous types, Android trims them), stored lists go through `StoredJson.Write`. A `JsonObject` goes into a `JsonArray` as `(JsonNode)`.
- **Nothing throws in normal operation**: waits that are cancelled on purpose use `Quietly.DelayAsync`; `catch (OperationCanceledException)` means the caller cancelled only with `when (token.IsCancellationRequested)`, else it is a time limit and a failure. Broken connections arrive as `HttpRequestException` or `IOException`: catch both.
- Times shown or sent as a wall clock go through `ProviderTime` (Europe/Berlin); parsed VVO times are UTC.
- Anything tied to a provider's ids is kept per provider and dropped on `ProviderRegistry.SelectionChanged` (`providers.md`).
- A changed DTO, mapping rule, stored format, page bridge or external service raises its number in `InterfaceSchemas` or `AppInterfaces`.
- View models: `ObservableObject`, `AsyncCommand`, `DisposableViewModel` (`OnUi` for the UI thread, `ListenToLocalization`), several properties in one `Notify(...)`. Never `IDisposable`: the container would keep every one until the window closes (`Dispose()` without the interface).

## Words
- Strings live in `IUiStrings`, `EnglishUiStrings`, `GermanUiStrings` and `CzechUiStrings`: a new one goes into all four, in the group it is used in; `{localization:Tr Group.Key}`. German and Czech are informal ("du").
- A transit app, not prose: the fact ("Pl. 3", "3 min wait", "As of 14:02"), no sentence where two words do, no caption that repeats its title, no full stop after a single line, nothing about how honest or modest the app is. Provider text stays as delivered, untranslated.
- Counted things go through `Format.Count("1 line|{0} lines", n)`, in Czech `one|few|many`.
- One word per thing. German: Störungen (from the VVO), Hinweise (on a journey), Suchoptionen, Verfolgte Verbindungen, Halte. English: disruptions, notices, search options, change (not transfer), choose (not pick), fare zone, simple map (Leaflet).
- Failures on screen are worded by `UserError.Text`, never `ex.Message`. Dates and times by `Format`, never the culture's short pattern.
- `README.md` and `LIESMICH.md` are the About page: prose with headings for laypeople, no lists, bold or quotes, both changed in the same step.

## Layout
- `DDjourneys.Core`: models, providers (VVO WebAPI, TRIAS, TLMS live vehicles, open data), services, map scenes, tracking logic, storage formats. No UI.
- `DDjourneys`: `Pages` (XAML and view models), `Controls`, `Support`, `Tracking/Schutzengel` (followed journeys), `Contract` (links from other apps), `Localization`, `Platforms/{Android,Windows,iOS}`, `Resources/Raw/wwwroot` (map, plan and notice pages).
- `DDjourneys.Tracking.Tests`, `docs/EXTERNAL_CONTRACT.md`, `tools/check.py`.

## Rules per area
| File in `.claude/rules` | Read it before touching |
| :- | :- |
| `ui.md` | any XAML, control, style, colour, animation, list |
| `shell-panes.md` | tabs, navigation, back, panes, headers, window sizes, folds |
| `journeys.md` | search, stopovers, bike to the stop, refresh, walking directions, timeline and journey page |
| `tickets.md` | fares and ticket advice |
| `following.md` | followed journeys, alerts, live notifications |
| `departures.md` | departures, line filter and search, kept boards, disruptions, starred lines |
| `providers.md` | VVO and TRIAS, the HTTP client, provider-bound storage |
| `maps.md` | maps, layers, plans, fare zones, offline tiles |
| `live-vehicles.md` | live and estimated vehicle positions, the ride page |
| `widgets.md` | widgets on Android and Windows |
| `ios.md` | anything under `Platforms/iOS`, iOS widgets and Live Activity |
| `android.md` | anything under `Platforms/Android`, the Release build |
| `windows.md` | anything under `Platforms/Windows` |
| `sharing-contract.md` | sharing, links to and from other apps, quick actions |
| `diagnostics.md` | logging, performance and leak checks, safe start |
| `ci.md` | workflows, packages and SDK versions, builds in the cloud |
