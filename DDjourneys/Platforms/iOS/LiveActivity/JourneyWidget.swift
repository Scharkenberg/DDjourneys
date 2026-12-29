import ActivityKit
import SwiftUI
import WidgetKit

@main
struct DDLiveBundle: WidgetBundle {
	var body: some Widget {
		DeparturesWidget()
		RouteWidget()
		NearbyWidget()
		NearbyStopsWidget()
		JourneyLiveActivity()
	}
}

struct JourneyLiveActivity: Widget {
	var body: some WidgetConfiguration {
		ActivityConfiguration(for: DDJourneyAttributes.self) { context in
			LockScreenView(state: context.state, isStale: context.isStale)
				.widgetURL(context.state.link)
		} dynamicIsland: { context in
			DynamicIsland {
				DynamicIslandExpandedRegion(.leading) {
					PhaseIcon(state: context.state).font(.title2)
				}
				DynamicIslandExpandedRegion(.trailing) {
					Countdown(state: context.state).font(.title3.weight(.semibold)).frame(maxWidth: 80)
				}
				DynamicIslandExpandedRegion(.center) {
					Text(context.state.title).font(.headline).lineLimit(2)
				}
				DynamicIslandExpandedRegion(.bottom) {
					VStack(alignment: .leading, spacing: 6) {
						NextStep(state: context.state)
						JourneyBar(state: context.state)
					}
				}
			} compactLeading: {
				PhaseIcon(state: context.state, isAlone: true)
			} compactTrailing: {
				if let short = context.state.short {
					Text(short).lineLimit(1)
				} else {
					Countdown(state: context.state).frame(maxWidth: 48)
				}
			} minimal: {
				PhaseIcon(state: context.state, isAlone: true)
			}
			.keylineTint(context.state.tint)
			.widgetURL(context.state.link)
		}
	}
}

private struct LockScreenView: View {
	let state: DDJourneyAttributes.ContentState
	let isStale: Bool

	var body: some View {
		VStack(alignment: .leading, spacing: 6) {
			HStack(alignment: .firstTextBaseline, spacing: 8) {
				PhaseIcon(state: state)
				Text(state.title).font(.headline).lineLimit(2)
				Spacer(minLength: 8)
				Countdown(state: state).font(.title3.weight(.semibold)).frame(maxWidth: 84, alignment: .trailing)
			}

			NextStep(state: state).opacity(isStale ? 0.6 : 1)
			JourneyBar(state: state)

			// The app sleeps (location off): the times are no longer kept up to date.
			if isStale, let asOf = state.asOf {
				Text(asOf).font(.footnote).foregroundStyle(.secondary)
			}
		}
		.padding(14)
	}
}

/// What to do next, and the delay.
private struct NextStep: View {
	let state: DDJourneyAttributes.ContentState

	var body: some View {
		VStack(alignment: .leading, spacing: 2) {
			Text(state.text).font(.subheadline).lineLimit(3)

			if let detail = state.detail {
				Text(detail).font(.footnote).foregroundStyle(.secondary).lineLimit(1)
			}
		}
		.frame(maxWidth: .infinity, alignment: .leading)
	}
}

/// Counts down by itself: no update is needed for it.
private struct Countdown: View {
	let state: DDJourneyAttributes.ContentState

	var body: some View {
		if let next = state.next, next > Date.now {
			Text(timerInterval: Date.now...next, countsDown: true)
				.monospacedDigit()
				.multilineTextAlignment(.trailing)
				.lineLimit(1)
				.minimumScaleFactor(0.7)
		}
	}
}

/// The way through the whole journey, moving with the clock; nothing before the start.
private struct JourneyBar: View {
	let state: DDJourneyAttributes.ContentState

	var body: some View {
		if state.phase != "wait", let start = state.start, let end = state.end, start < end {
			ProgressView(timerInterval: start...end, countsDown: false, label: { EmptyView() }, currentValueLabel: { EmptyView() })
				.tint(state.tint)
				.accessibilityHidden(true)
		}
	}
}

private struct PhaseIcon: View {
	let state: DDJourneyAttributes.ContentState
	/// The small forms of the Dynamic Island: no text beside it, so VoiceOver gets it here.
	var isAlone = false

	var body: some View {
		Image(systemName: state.symbol).foregroundStyle(state.tint).accessibilityHidden(!isAlone).accessibilityLabel("\(state.title). \(state.text)")
	}
}

private extension DDJourneyAttributes.ContentState {
	var symbol: String {
		switch phase {
		case "risk": "exclamationmark.triangle.fill"
		case "cancelled": "xmark.octagon.fill"
		case "walk": "figure.walk"
		case "ride": "tram.fill"
		default: "clock"
		}
	}

	var tint: Color {
		switch phase {
		case "risk": .orange
		case "cancelled": .red
		default: .teal
		}
	}

	/// Opens the followed journeys at this one (IosLifecycle.Open).
	var link: URL? {
		var parts = URLComponents()
		parts.scheme = "ddjourneys"
		parts.host = "followed"
		parts.queryItems = [URLQueryItem(name: "plan", value: plan)]
		return parts.url
	}
}
