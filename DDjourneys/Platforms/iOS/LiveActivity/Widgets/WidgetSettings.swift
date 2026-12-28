import AppIntents
import Foundation

// What one chooses under "Edit Widget". iOS keeps the choice and draws the form from the metadata build.sh extracts from this
// file: titles and defaults must stay plain literals.

struct StopEntity: AppEntity {
	static let typeDisplayRepresentation: TypeDisplayRepresentation = "Stop"
	static let defaultQuery = StopQuery()

	/// "id|name|city": says everything, so a kept choice needs no network.
	let id: String

	var place: BoardService.Place { PlaceKey.read(id) }

	var displayRepresentation: DisplayRepresentation { DisplayRepresentation(title: "\(place.name)", subtitle: "\(place.city)") }
}

struct StopQuery: EntityStringQuery {
	func entities(for identifiers: [String]) async throws -> [StopEntity] {
		PlaceKey.remember(identifiers)
		return identifiers.map { StopEntity(id: $0) }
	}

	func entities(matching string: String) async throws -> [StopEntity] {
		try await PlaceKey.search(string, stopsOnly: true).map { StopEntity(id: $0) }
	}

	func suggestedEntities() async throws -> [StopEntity] { PlaceKey.suggestions(stopsOnly: true).map { StopEntity(id: $0) } }
}

/// A stop, an address or a sight: the ends of a route.
struct PlaceEntity: AppEntity {
	static let typeDisplayRepresentation: TypeDisplayRepresentation = "Stop or place"
	static let defaultQuery = PlaceQuery()

	let id: String

	var place: BoardService.Place { PlaceKey.read(id) }

	var displayRepresentation: DisplayRepresentation { DisplayRepresentation(title: "\(place.name)", subtitle: "\(place.city)") }
}

struct PlaceQuery: EntityStringQuery {
	func entities(for identifiers: [String]) async throws -> [PlaceEntity] {
		PlaceKey.remember(identifiers)
		return identifiers.map { PlaceEntity(id: $0) }
	}

	func entities(matching string: String) async throws -> [PlaceEntity] {
		try await PlaceKey.search(string, stopsOnly: false).map { PlaceEntity(id: $0) }
	}

	func suggestedEntities() async throws -> [PlaceEntity] { PlaceKey.suggestions(stopsOnly: false).map { PlaceEntity(id: $0) } }
}

enum BoardKind: String, AppEnum {
	case departures
	case arrivals

	static let typeDisplayRepresentation: TypeDisplayRepresentation = "Shows"
	static let caseDisplayRepresentations: [BoardKind: DisplayRepresentation] = [
		.departures: "Departures",
		.arrivals: "Arrivals"
	]
}

struct DeparturesSettings: WidgetConfigurationIntent {
	static let title: LocalizedStringResource = "Departures"

	@Parameter(title: "Stop")
	var stop: StopEntity?

	@Parameter(title: "Shows", default: .departures)
	var kind: BoardKind

	@Parameter(title: "Only these lines (3, 11)")
	var lines: String?
}

struct RouteSettings: WidgetConfigurationIntent {
	static let title: LocalizedStringResource = "Route"

	@Parameter(title: "From")
	var from: PlaceEntity?

	@Parameter(title: "To")
	var to: PlaceEntity?
}

/// Departures around the device. The size decides how many of each stop are shown.
struct NearbySettings: WidgetConfigurationIntent {
	static let title: LocalizedStringResource = "Departures nearby"

	@Parameter(title: "Stops", default: 3, controlStyle: .stepper, inclusiveRange: (1, 5))
	var stops: Int

	@Parameter(title: "Radius in metres", default: 500, inclusiveRange: (100, 2000))
	var radius: Int

	@Parameter(title: "Only these lines (3, 11)")
	var lines: String?
}

struct NearbyStopsSettings: WidgetConfigurationIntent {
	static let title: LocalizedStringResource = "Stops nearby"

	@Parameter(title: "Radius in metres", default: 500, inclusiveRange: (100, 2000))
	var radius: Int
}

/// The refresh button: iOS asks for a new timeline after every intent of a widget, so there is nothing else to do.
struct RefreshIntent: AppIntent {
	static let title: LocalizedStringResource = "Refresh"
	static let isDiscoverable: Bool = false

	func perform() async throws -> some IntentResult { .result() }
}

/// Places as text, and the ones chosen last: offered before anything is typed.
enum PlaceKey {
	private static let store = "places"
	private static let first = ["33000028|Hauptbahnhof|Dresden", "33000037|Postplatz|Dresden"]

	static func read(_ id: String) -> BoardService.Place {
		let fields = id.split(separator: "|", omittingEmptySubsequences: false).map(String.init)
		return BoardService.Place(id: fields[0], name: fields.count > 1 ? fields[1] : fields[0], city: fields.count > 2 ? fields[2] : "")
	}

	static func search(_ text: String, stopsOnly: Bool) async throws -> [String] {
		let text = text.trimmingCharacters(in: .whitespaces)

		if text.count < 2 { return suggestions(stopsOnly: stopsOnly) }

		return try await BoardService.places(matching: text, stopsOnly: stopsOnly).map { "\($0.id)|\($0.name)|\($0.city)" }
	}

	static func suggestions(stopsOnly: Bool) -> [String] {
		let known = UserDefaults.standard.stringArray(forKey: store) ?? []
		return (known + first.filter { !known.contains($0) }).filter { !stopsOnly || Int(read($0).id) != nil }
	}

	static func remember(_ ids: [String]) {
		let known = UserDefaults.standard.stringArray(forKey: store) ?? []
		let new = ids.filter { !known.contains($0) }

		if !new.isEmpty { UserDefaults.standard.set(Array((new + known).prefix(10)), forKey: store) }
	}
}
