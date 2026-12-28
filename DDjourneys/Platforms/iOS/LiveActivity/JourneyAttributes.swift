import ActivityKit
import Foundation

/// What the Live Activity shows. Compiled into both the bridge in the app and the extension: ActivityKit matches the two
/// by the name of the type and its coding.
struct DDJourneyAttributes: ActivityAttributes {
	struct ContentState: Codable, Hashable {
		var plan: String
		/// The app's words, in the language chosen there.
		var title: String
		var text: String
		var detail: String?
		/// When the app last said something ("As of 14:54"), shown once it is out of date.
		var asOf: String?
		/// The platform to go to, or "!" for a risk.
		var short: String?
		/// "risk", "cancelled", "walk", "ride" or "wait".
		var phase: String
		/// The next thing to do (countdown).
		var next: Date?
		/// The whole journey (progress bar).
		var start: Date?
		var end: Date?
	}

	var kind = "journey"
}
