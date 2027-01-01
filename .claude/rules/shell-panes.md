---
paths:
  - "DDjourneys/AppShell.xaml*"
  - "DDjourneys/App.xaml*"
  - "DDjourneys/MauiProgram.cs"
  - "DDjourneys/Support/{Pane,Panes,Page,Framed,Plain,Tab,Fold,Narrow,Routes,Glass}*.cs"
  - "DDjourneys/Controls/PageHeader.cs"
  - "DDjourneys/Controls/Sheet*"
  - "DDjourneys/Pages/*.xaml.cs"
  - "DDjourneys/Platforms/**/*{Shell,Back,TabBar,Fold,Window,Header}*.cs"
---
# Navigation, panes, windows

## Tabs
- The same four tabs on every device: Plan, Departures, Map, Settings (`AppShell.xaml`, one `TabBar`). Nothing asks for the idiom. Settings holds settings only.
- Tab contents have no explicit routes, only the tabs do: a relative push of `departures` or `map` then resolves to the registered page and not to a shell element (which throws).
- To a tab's first page: `TabRoots.OpenAsync` (absolute `//route`, unwinds that tab and closes its panes); only switching to it: `TabRoots.Show`. A tap on the tab one is on goes to its first page. To the planner: `Panes.ToStartAsync`, which also closes the panes of every tab. Never push another tab's root.
- A page of a tab's type **with parameters** (a stop's board, a map with a scene) opens from the page that asks, never in its tab. So the same stop can be open twice.
- Links from outside land on the planner and open their page from there (`ContractInbox.ShowAsync`); only the map without parameters goes to its tab.
- A tab's page is built when first opened and stays alive. `ApplyQueryAttributes` is not called on a tab's root without a query: set the default state in `OnAppearing`.
- Shell reports a tab switch as `Replace` although the page stays: `PageTeardown.IsLeavingForGood(args, page)`, always with the page.
- The start screen (planner or map) is set in the `AppShell` constructor, before anything shows.

## Panes
- **One rule** (owner): every page opens beside the page that asked, settings, searches and pick maps included; where there is no room it stands in its place, alone. So turning a phone builds nothing anew (it showed the planner first for 0.7 s, owner 2026-12-30). Only iOS pushes in a narrow window while no pane is open, for UIKit's back swipe (`Panes.Pushes`). So every page derives from `PanePage` (or `PlainPage` when it only binds), is registered in `AppShell`, opens with `Panes.GoToAsync(route, parameters, from)` and answers with `Panes.ReturnAsync(this, Routes.Answer(...))`. Never `Shell.GoToAsync(route)` or `".."`.
- Widths: `DensityProfile.PaneWidth` per pane (360, Compact 320), at most five. The current page is the host, the others are lent to it, not pushed.
- Android and iOS tell the page its new width before the first layout (`PanePage.Expect`), so no frame has the old number of panes.
- Pages iOS has pushed become panes in a wide window, before the turn begins and in one go (`Panes.Gather`: UIKit pops, Shell follows; Shell's own way starts a turn of the UI loop later and showed the old page sideways first), as new page instances on the same view models (`PaneRules.Recreate`: a new page with a view model needs a line there, one without gives its `RecreationQuery`). Never set a registered route on a page that is pushed: Shell pushes a new, empty page of that route instead (`PanePage.OpenedAs`).
- **A view with native views never moves to another parent.** Structure is built before the handler exists; panes only change their cell in `PaneFrame`.
- A lent page's own `IsLoaded` is always false (ask a view on it), its dialogs go through its own `DisplayAlertAsync`, popups on `DialogPage`. What it must stop goes into `OnLeftForGood`; whether it is seen comes from `OnOwnVisibility`.
- `OnBeside(next)` tells a page what stands right of it: the results outline the card of the open journey.
- A page beside another stays in view while the other changes something: it listens, `OnAppearing` does not come. A tab's own page that comes back into view hears `OnOwnVisibility(true)`, not `OnAppearing`: what it must bring up to date goes there too.
- **One title row** (owner): every page in view has its own header (title or `Say`, its `HeaderActions`) above its column, all in `FramedPage.Heads`, whose columns are the frame's. A page out of sight has no title and no buttons on screen. In tabletop only the pane above the fold has one.
- A page replaces what stands right of the one it was opened from. What belongs to nothing that is open (the planner's bell and disruptions) opens at the end (`NavigateAsync(..., atEnd: true)`), so Back leads to what was there.

## Back
- One path at every width, a wider window only shows more of it. The arrow stands in the first column and only when something lies before it, the cross always on the last one; both take the same step back.
- Deepest pane first, then the page, then the tab. One entry point: `Panes.GoBack()`. Android: `PaneBackCallback` and `TabBackCallback`, whose enabled state must be right beforehand (predictive back). Windows: Esc, Alt+Left, the mouse's back button.

## Page and header
- Shell's title bar is off everywhere; `FramedPage` puts `PageHeader` and the `Body` into one frame, the header at the same height everywhere. XAML content goes to `Body`. No toolbar items (nothing shows them).
- On iOS the header is a layer over the body (`ios.md`).
- Every layout inside the header needs `SafeAreaEdges.None`, or it pads itself by its own height and grows without end.
- **A page opens with what the first screen shows** (`HoldBackAfter`): 48 ms after it is drawn the other sections follow, one per pass of the UI loop. Four on plain pages, the planner its first (where, when and search in one), the journey three with four rows of its timeline (`ShowRest`), the followed journeys two. Only what stands below the first screen or shows late anyway is held back, never what pushes something down. Measure with the `[Perf]` lines; a cut that does not show there goes out again.

## Windows and folds
- Layout asks the window, never idiom or orientation. What a page scrolls wears `StyleClass="PageBody"` (at most 672 wide, centred); lists grow their side margins (`PageSides.Widen`). No `MaximumWidthRequest` on something with side margins and wrapping text (its last line is cut). Maps and plans fill the window.
- Folds: `Support/Folds` (Jetpack WindowManager on Android, the division region on iOS 27.1). Vertical fold: panes on both sides, nothing on the hinge. Horizontal: only while half open, the deepest pane above.
