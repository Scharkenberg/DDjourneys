---
paths:
  - "DDjourneys/**/*.xaml"
  - "DDjourneys/Controls/**"
  - "DDjourneys/Pages/**"
  - "DDjourneys/Support/**"
  - "DDjourneys.Core/Theming/**"
---
# UI: look, tokens, motion, lists

## Owner's rules
- **Nothing moves vertically**, in no transition: no vertical translation, no scale. Panes move sideways (120 ms), page bodies fade in (80 ms, after a navigation; on iOS the system blends the pages, 100 ms; a page one comes back to stands there at once), everything else fades in 120 ms at most. No exit fades, cascades or staggers, no hidden content waiting for an entrance.
- **Nothing that arrives late sits above what is shown**: status lines and late notes go under the list, a row that may fill later has its place from the start.
- **Nothing is fixed under the page header**; the stop, the searched journey and the times scroll with the page. Only what one types into while the list below changes stays (place search, disruptions filter). Opened in a low window both have their field in the title's place (`PageHeader.Take`), the disruptions their switch beside it: the keyboard left no line of the list.
- `Motion.Enabled` (the setting and the system's reduced motion) is the one switch. `MotionTicker` makes every MAUI animation jump to its end, so **no `if (Motion.Enabled)` around an animation**; only endless loops, `ScrollToAsync`, the pointer light and `EnterPage` ask it. The pressed state is always shown.
- UI text is sparse. Not a setting: disruptions, maps (they have a tab or an icon).
- The accent is for what can be tapped. Status words are muted, facts are plain text.
- System high contrast is the default choice, never forced. Simple mode is one switch.

## Tokens
- Spacing (`Space*`, `Pad*`), text (`Font*`) and the chip widths are rewritten while the app runs: `DynamicResource`, never `StaticResource`, never a literal. `Hit*` is static, `Dense.*` scales it. `StaticResource` or a literal text size fails `tools/check.py`.
- Text sizes only through `Font*`; radii only through `Support/Corners` (round shapes on iOS, small corners elsewhere).
- Every page holds at 300 of content (280 in a card): one star column, rows of things wrap or scroll sideways. A size that must shrink in a narrow pane is a token in `Support/Narrow`, not a branch in a page. The tokens are written on the page's content, in a pane too (`PaneSlot.Dressed`): what the content was made with would hide any written around it.
- Sizes: `HitIcon` icon buttons, `HitIconTight` icons in rows and cards, `HitButton` every button (the low style is the owner's wish; Apple asks for 28 pt at least and suggests 44, Material suggests 48). Nothing to tap is under 28; on a map or a widget it is 40 or more, `HitRowTight`, `HitRow`.
- Theme colours never go into triggers or visual states (an unapplied setter drops the `DynamicResource`): `support:Themed`. In code switch to another token with `SetDynamicResource` (`Clear`), never remove one.
- `OnTime` and `Delay` are checked against `Bg` and `Surface` only: not as text on `Raised`. Under a window material `Bg` is translucent: never use it as a text colour.

## Building blocks
- A class style reaches only its exact type unless it has `ApplyToDerivedTypes`. `Chip` and `ChipButton` styles are for `Border`, a `Button` with them is unstyled.
- `controls:RowCard`: a card of rows with hairlines between visible rows; no dividers by hand. Card outlines and dividers wear `Hairline`, controls `Outline`.
- `controls:ChipButton`: every tappable chip, segments included (`IsOn` = toggle, tonal when off, filled when on). `controls:LinkButton`: tappable text. `controls:LineChip`: a line (`Look` from `ModeChips`, shared objects: compare by reference, never change one); `IsWalk` for walks. `Chip` pills are never tappable.
- `controls:TimeNote`, `DelayNote`, `FactLine`, `StatusBlock` hide themselves while they have nothing to say: no "HasX" property for them. `StatusBlock` is the one status line of a page (empty, note, failure with "Try again").
- Settings rows: `SwitchRow`, `SliderRow` (bounds before the bound `Value`), `CheckRow`/`ChoiceSection` for one of many, `SectionRow` for a page (`Route`, no command). A plain stored switch binds `Settings.X` directly.
- Questions are a `ChoiceSheet`, popups a `Sheet` with rows (no rim or shadow of the popup itself). A `ScrollView` that is to be as tall as its content must not fill, and neither may its content: MAUI then takes all the height offered.
- Icons: `IconGlyph` paths on a 24 grid; `Icon` is one native shape. A `Button` cannot show one: tappable border plus `Icon`. `Map` opens the map, `MapPin` is a place or where a vehicle is.
- A control **is** its container (`IconButton` a `Border`, `JourneyCard` the card), never a `ContentView` around one. Hidden XAML children still get native views: what most rows do not show is a `LazyView`.
- Large text in a narrow pane, or a pane under 330 (`Stacked`, a token of the pane, `Narrow`): the second of two columns goes below the first (`Stacks.Below` on a grid that names two rows; `DepartureGrid` for a departure), so no word breaks and nothing is cut; at the largest text (`Huge`) two short buttons too. A hyphenated name that may wrap goes through `Format.Breakable`, minutes keep a no-break space before their unit. Look at a new row at 200 % on 411, at 130 % on 320 and in a split screen beside the camera (280 to use). `SystemAccessibility.TextScale` is what body text really grows by: Android 14 makes 16 sp only 28 dp at 200 %.
- `controls:BesideOrBelow`: two views in one row where the pane is wide enough, else stacked. A phone on its side has width and no height: what stands above a list goes into one row there. In a pane too narrow for that, and on a small phone, the row of days is left out (`DayStrip`, a token of the pane, `Narrow`). The planner has two columns in a low window, so that its search button is in view.
- Where text in the same card ends at the right edge, the last icon button of a row has `Nudge.IconAtEdge`: its picture, not its target, ends at the content.
- `FlexLayout` counts an item's margin twice: write half the gap. Wrapping rows need `AlignContent="Start" AlignItems="Start"`; there is no column spacing.
- Stop names: `StopLabel.Split` is the one rule for name and city; `StopNameView`. Names in headers and cards are one line that scrolls sideways.
- Typed fallbacks in bindings (`{x:Static}`) or none: a text fallback for an enum throws once per card.
- Never set a bindable property from its own change notification when a parent hangs on it (page bodies stood without a parent, no theme reached them).

## Times and delays
- "19:01 (+2)": the expected time, then its distance from the timetable, smaller, 2 behind it (a margin of 1 in a `FlexLayout`), green when early or on time. No unit, "(+0)" only with live data and not in lists of stops, no struck planned time. `Format.Delay`, `Format.DelayAlone`.
- Times stand in columns with tabular digits (`support:Digits.Tabular`); not the large ones of a journey card, where they tear a hole behind every 1.
- Lines are ordered by `LineOrder`.

## Lists
- Refresh in place: `CollectionSync.Show` (same order) or `CollectionSync.Merge`; never `Clear` and `Add` (blinks, loses the scroll position). A replaced item keeps its views and only swaps the binding context, so a control in a row must cope with a second one.
- What moves with the clock is a property of the row, not part of what is compared. A list inside such a row stays the same object.
- Buttons in rows bind `{Binding Owner.XCommand}`; no ancestor lookups. A binding with a `Source` names its `x:DataType` (they are compiled). Commands never report "busy" through `CanExecute` (every row greyed out).
- A distance that differs on iOS goes into `Support/Nudge.cs`, no `{OnPlatform}` (reflection on Windows).
- Lists in folded sections stay unbound until opened. A `CollectionView` inside a `ScrollView` does not virtualise. A card in a list never gets children while it is bound.
- Toggles are optimistic: they flip at the tap, the truth follows.

## Theme
- `Theme.Apply` writes the application's resources in place and reaches everything under a window. A tree outside (own popups, panes) calls `Theme.Track`; for a lent page that is its `PaneSlot`.
- Colour sets are checked for contrast (ink 7:1; muted, accent and status 4.5:1; the accent also on `AccentSoft` and `Raised`, where buttons and chips carry it). The contrast set never has a material. Choosing a window material switches pure black off.
- Line colours for colour vision (`ModeColorSets`): 12 Lab units apart under the simulation, 4.5:1 on white. The simulated colour is gamma-encoded: make it linear again before Lab.
- Simple mode acts live (`SimpleMode.Current`): largest text, density Touch, simple cards, advanced controls gone. Bind `IsVisible` on the element itself, no wrapper around it.

## Accessibility
- An icon is decorative, its holder carries `SemanticProperties.Description`; never on an `Entry` (TalkBack reads it instead of the text). `Title` and `Section` labels are headings.
- `SystemAccessibility` feeds text scale, reduced motion, contrast and screen reader into `Dense`, `Motion`, `Icon` and the web pages.
- What is chosen says so: `support:Chosen.IsOn`. Rows and links on Windows get focus and Enter from `KeyPress`, through `Motion.Feedback`.
- Search and key fields switch spell check and prediction off.
- Every tappable surface carries `support:Motion.Feedback`, except inside a tappable card. Never beside the toolkit's touch behavior (two listeners on one view).

## Traps
- MAUI's `Loaded` calls a new subscriber at once when the view is loaded: as a wake-up in a loop it froze the app. Waits in loops must not be able to finish synchronously.
- Timers on pages: `PageTimer`. MAUI's own keeps a page alive for good on Android.
- `BoxView`, `Rail` and `Icon` have their own native handlers; dots of a rail stand on one grid counted from the top of the scrolled content.
- A `RefreshView` runs its command whenever `IsRefreshing` turns true, also when the view model did it; a pull that does nothing must still reset it.
