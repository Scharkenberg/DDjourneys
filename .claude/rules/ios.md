---
paths:
  - "DDjourneys/Platforms/iOS/**"
  - "DDjourneys/Support/{Glass,Corners,SystemAccent}.cs"
  - ".github/workflows/_ios.yml"
---
# iPhone and iPad

The owner tests on an iPhone SE, an iPad mini and a virtual iPhone, all iOS 27. No Mac, a free Apple account: signed while installing, 7 days. **So nothing that needs a paid account**: no push, no associated domains, no critical alerts, few App IDs (one extension for everything).

`net11.0-ios` is a target only on macOS or when named. Compile check on the PC: `-f net11.0-ios -r iossimulator-arm64`, Debug. The app and its Swift are built on GitHub only (`ci.md`).

## Requests
- They go through `NSUrlSessionHandler` (`ApiClient.SystemHandler`, set in `Program.Main`): in the Native AOT builds 358 and 361 every name lookup through .NET's sockets failed on the virtual iPhone while the web view worked (cause unknown). The session's cache and cookies stay off. App Transport Security applies: all our hosts pass (TLS 1.3), a plain `http://` notice link opens in the browser.
- `ClientWebSocket` (TLMS) still uses sockets.

## Native AOT (Release, owner)
- Only `dotnet publish` makes it, on GitHub. Everything is trimmed fully: **nothing may be found by reflection**. A type or member looked up by name needs `DynamicallyAccessedMembers` (`LocalizedText`) or its assembly kept whole (`TrimmerRootAssembly`: ProjNET, without which no VVO coordinate converts).
- An Objective-C class of a framework loaded at run time needs a `ReferenceNativeSymbol` with `SymbolMode="Ignore"`, else the link fails (`DDLiveBridge`).
- Some calls of the iOS SDK throw "not supported when using NativeAOT" without a warning at compile time (`BlockLiteral` with a type and a method name: give the signature instead). Only a start on a device shows them. Checked in the compiled code on 2026-12-29: `SpokenGroup` was the app's only such call.
- Markup extensions of ours carry `[AcceptEmptyServiceProvider]`, bindings in code are lambdas. Check in the cloud: the type check with `-p:PublishAot=true -p:IsAotCompatible=true` shows no IL warning.

## Look (owner)
- iOS's shapes and materials, our colours: sizes, spacing, line colours, icons and timeline are the shared ones. iOS only, the other platforms keep theirs.
- **What floats is glass** (`support:Glass.Kind`: header buttons, sheets, map cards; `GlassView`), what is read never is. None inside a translucent view. The page's ground is `Backdrop`.
- Widgets on tinted or clear Home Screens keep only opacity: chips faint, never filled.

## Header and tab bar
- The header is a layer over the body (`FramedPage`): the body scrolls under a frosted bar. `HeaderInset` hands its height to UIKit (`AdditionalSafeAreaInsets`; on the **parent** for a tab's root page, Shell clears the page's own).
- The tab bar floats: what scrolls runs under it and UIKit gives it the end. A body `Grid` around a scroller sets `SafeAreaEdges="None,Container,None,None"`; a body that does not scroll (map, plans) keeps the default. Lists that fill a page get their insets switched back on by `NativeStyling`. MAUI knows nothing of them and takes offset 0 for the top (a new layout, a new source, the end of a refresh): `ListHandler` puts the list back below the header. Header and status bar change their height in a turn and UIKit leaves the offset: what stood at its top stays there (`FollowTop`, lists and `ScrollHandler`). It also makes the list's controller a child of the page's: without a parent a pushed page's list had a safe area of zero.
- Large text: MAUI enlarges every font by the factor of body text. `Theme.SizeOf` lets the tokens above 17 grow by no more points than body text does (as Apple's styles), `Narrow.SmallTime` fits the two times of a card to the pane, a button's words shrink (`NativeStyling`).
- Web views get no insets: `env(safe-area-inset-bottom)` in the page.
- MAUI opens a grid's row to its minimum height only when the grid fills its cell: the header's title holds the row open.
- `SetNavBarVisibilityAnimationEnabled` is off and Shell's bar hidden before the first layout, else a page slides up on a tab's first opening.
- No page fade of MAUI's: `Loaded` comes up to 230 ms late. iOS blends the tabs itself, and pages through a `CATransition` of 100 ms on the navigation view (`QuietShellRenderer`).
- `[UI] ... does not settle` in the log is a layout loop.
- After a turn UIKit gives the tab bar its new height but leaves it where the higher one began (y 307, height 64 of 390): `FloatingTabBar.UpdateLayout` puts it back to the bottom.

## Native details
- **A view with a spoken description and buttons in it**: MAUI makes it one element, which hides the buttons from VoiceOver. `SpokenGroup` turns every described layout, border and content view into a group (description first, then its buttons); nothing to do per page.
- MAUI's `TryOpenAsync` says no to every scheme missing in `Info.plist`: open and look at the answer. PDFs and shares go through `FileSharing` (system preview; the iPad's share sheet hangs at the last touch).
- A `Border` is its native view's own colour, corner and line (`PlainBorder`); MAUI draws only unequal corners, dashes, gradients and the glass panels. Content is cut at the corners only where the border has no sideways padding.
- Icons are one shape layer (`IconHandler`). A view that overrides `Draw` paints its background into the picture: clip it, `CornerRadius` alone rounds nothing.
- Text fields without MAUI's accessory (its X raises `Completed`). The accent colour cannot be read.
- `UNNotificationInterruptionLevel`: `Passive2`/`Active2`, the old members have wrong values. Passive ones are not seen: gentle is a banner without sound.

## Following
- A Live Activity (`LiveActivity`, Swift; built and embedded by `build.sh`, called through `LiveActivityBridge`). It can be **started only while the app is in front** (`OnForeground` tries again); without it the quiet notification stands in. Countdown and bar run by themselves.
- **Location off is ordinary.** Never ask for "Always". One line on the followed journeys page says what it means. When on: only while the app is not in front, the coarsest accuracy (3 km), 100 m only after it was suspended during a journey, never in Low Power Mode.
- A Live Activity out of date says "As of".

## Widgets (`LiveActivity/Widgets`)
- Swift on its own: asks the VVO itself (`BoardService`, a small copy of Core's rules). **A changed VVO rule, filter or DTO is changed there too.** Nothing is shared with the app, words are in `Strings/{en,de,cs}.strings` (system language), settings are iOS's own form.
- One load is spread into a picture per minute for 40 minutes; iOS grants 40 to 70 reloads a day. Rows are kept by time, never by number, and it loads again before a stop runs out (`reload`); in vain ever more seldom.
- "No departures" is said only when the service says so; when the known ones have left it is "Not updated".
- What cannot be travelled counts as cancelled, by the rules of `JourneyFeasibility`.
- `build.sh` calls `appintentsmetadataprocessor` itself: without its result the settings form is empty.
- Nearby ones take one coarse fix per load and name an old one. `VvoGrid` is `VvoCoordinateConverter` in Swift.
- A settings title is also its placeholder: two words at most.
- The app's permission questions: `Info.plist` (English) and `Words/{de,cs}.strings`.
