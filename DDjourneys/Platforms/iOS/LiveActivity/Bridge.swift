import ActivityKit
import Foundation

/// The app's way to ActivityKit, which only Swift can call. LiveActivityBridge.cs sends these messages through the
/// Objective-C runtime; every method takes one object and answers a number.
@objc(DDLiveBridge)
public final class DDLiveBridge: NSObject {
	private typealias Journey = Activity<DDJourneyAttributes>

	private static let gate = NSLock()
	/// The journey (and its day, for a repeating one) whose Live Activity was shown last, until this class ends it: also a new
	/// run of the app then knows that one that is gone was swiped away.
	private static var shownPlan: String? {
		get { UserDefaults.standard.string(forKey: "live.plan") }
		set { UserDefaults.standard.set(newValue, forKey: "live.plan") }
	}

	nonisolated(unsafe) private static var ending: Set<String> = []
	nonisolated(unsafe) private static var last: Task<Void, Never>?

	/// Starts or updates the one Live Activity. 1: shown. 2: the user has swiped this journey's away, so it stays away.
	/// 0: not possible (switched off in the settings, or the app is not in front, where alone one can be started).
	@objc(show:)
	public static func show(_ json: NSString) -> Int {
		gate.lock()
		defer { gate.unlock() }

		let decoder = JSONDecoder()
		decoder.dateDecodingStrategy = .secondsSince1970

		guard let state = try? decoder.decode(DDJourneyAttributes.ContentState.self, from: Data((json as String).utf8)) else {
			NSLog("DDLive: content not readable")
			return 0
		}

		guard ActivityAuthorizationInfo().areActivitiesEnabled else { return 0 }

		let plan = "\(state.plan) \(Calendar.current.ordinality(of: .day, in: .era, for: state.start ?? state.next ?? .now) ?? 0)"

		// Past its next event without an update it is out of date, and says so ("as of").
		let content = ActivityContent(state: state, staleDate: state.next.map { $0.addingTimeInterval(180) } ?? state.end)

		if let current = Journey.activities.first(where: isLive) {
			shownPlan = plan
			enqueue { await current.update(content) }
			return 1
		}

		if shownPlan == plan { return 2 }

		do {
			_ = try Journey.request(attributes: DDJourneyAttributes(), content: content, pushType: nil)
			shownPlan = plan
			return 1
		} catch {
			NSLog("DDLive: not started: \(error)")
			return 0
		}
	}

	/// Ends whatever is shown.
	@objc(end:)
	public static func end(_ unused: NSString) -> Int {
		gate.lock()
		defer { gate.unlock() }

		shownPlan = nil

		return end(Journey.activities.filter(isLive))
	}

	/// Ends what an earlier run of the app left behind and is over.
	@objc(sweep:)
	public static func sweep(_ unused: NSString) -> Int {
		gate.lock()
		defer { gate.unlock() }

		return end(Journey.activities.filter { isLive($0) && ($0.content.state.end ?? $0.content.state.next ?? .distantPast) < Date.now })
	}

	private static func isLive(_ activity: Journey) -> Bool {
		(activity.activityState == .active || activity.activityState == .stale) && !ending.contains(activity.id)
	}

	private static func end(_ activities: [Journey]) -> Int {
		for activity in activities {
			ending.insert(activity.id)
			enqueue { await activity.end(nil, dismissalPolicy: .immediate) }
		}

		return activities.count
	}

	/// One after the other: a late update must not overtake the end.
	private static func enqueue(_ work: @escaping () async -> Void) {
		let previous = last

		last = Task {
			await previous?.value
			await work()
		}
	}
}
