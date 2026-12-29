---
paths:
  - "DDjourneys.Core/Contract/**"
  - "DDjourneys/Contract/**"
  - "DDjourneys/Support/Sharing/**"
  - "DDjourneys/Support/AppShortcuts.cs"
  - "docs/EXTERNAL_CONTRACT.md"
---
# Sharing, links, quick actions

- **Contract** (`ddjourneys://`, version 1): `docs/EXTERNAL_CONTRACT.md` is the specification, change both together. Keywords (`@here`, `@home`, `@start`) resolve to what the user has set up; what cannot be resolved opens the planner and asks. Android also reads `geo:`; no share target.
- Replies nobody tapped for go at once to companions only (`ContractCallbackPolicy`), else after a question. Requests are logged as `[Contract vN]`.
- **Journeys**: `JourneyShareModel` is the single source for text and picture. Provider notices are never shared.
- **Stops**: `StopShare` builds the app's link and a `geo:` link (also the QR code). Without coordinates neither code nor `geo:`; nothing is invented. There is no verified address form of a web planner.
- The QR engine is vendored source (QRCoder 1.5.1, headers say what was cut): keep its style, never add the package.
- **Quick actions** (`AppShortcuts`, one queue): "take me home" and "departures from here"; published only when labels or build changed.
