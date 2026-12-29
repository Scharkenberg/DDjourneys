import Foundation

/// One line of a widget: a departure (arrival) of a stop, or a journey.
struct BoardRow: Codable {
	var line: String
	var mode: Mode
	/// Where the vehicle goes; empty for a journey.
	var direction = ""
	var platform = ""
	/// The expected time: when it leaves the stop, or when one has to set out.
	var time: Date
	/// Minutes late (early: below zero); nil without live data.
	var delay: Int?
	var isCancelled = false
	/// Journeys: the arrival, the walk to the first stop in minutes, the lines after the first.
	var arrival: Date?
	var walk = 0
	var changes: [String] = []
	/// The nearby widgets: the stop the row belongs to.
	var near: NearStop?

	/// A stop itself, without a departure: it never leaves.
	static func stop(_ stop: NearStop) -> BoardRow { BoardRow(line: "", mode: .other, time: .distantFuture, near: stop) }

	var isStop: Bool { near != nil && time == .distantFuture }

	/// The whole way on foot, whenever one likes.
	static func onFoot(_ minutes: Int) -> BoardRow { BoardRow(line: "", mode: .walk, time: .distantFuture, walk: minutes) }

	var isOnFoot: Bool { mode == .walk }

	enum Mode: String, Codable { case tram, bus, suburban, train, ferry, cableCar, onDemand, walk, other }
}

/// What the service answered, kept on the device for the time it cannot be reached.
struct Board: Codable {
	var rows: [BoardRow]
	var asOf: Date
	var isStale = false
	/// The nearby widgets: where the device was.
	var around: Fix?
	/// How often in a row the service could not be asked since.
	var failures: Int?

	/// The rows still worth showing: what left more than a minute ago is gone (WidgetSnapshot.Upcoming).
	func upcoming(at date: Date) -> [BoardRow] { rows.filter { $0.time > date.addingTimeInterval(-60) } }

	static func load(_ key: String) -> Board? {
		UserDefaults.standard.data(forKey: key).flatMap { try? JSONDecoder().decode(Board.self, from: $0) }
	}

	/// Boards of widgets that are gone, or of a stop chosen before, go after a day.
	func save(_ key: String) {
		let store = UserDefaults.standard

		guard let data = try? JSONEncoder().encode(self) else { return }

		store.set(data, forKey: key)

		var kept = store.dictionary(forKey: "boards") as? [String: Date] ?? [:]
		kept[key] = .now

		for (old, at) in kept where at.timeIntervalSinceNow < -24 * 3600 {
			store.removeObject(forKey: old)
			kept[old] = nil
		}

		store.set(kept, forKey: "boards")
	}
}

/// The little of the VVO WebAPI the widgets need, read like the app reads it (DDjourneys.Core/Providers/Vvo). The extension
/// asks for itself: it runs while the app does not, and shares no storage with it (an app group is nothing a free Apple
/// account is sure to get). A change of the interface is made there and here.
enum BoardService {
	private static let base = "https://webapi.vvo-online.de"

	private static let session: URLSession = {
		let configuration = URLSessionConfiguration.ephemeral
		configuration.timeoutIntervalForRequest = 8
		return URLSession(configuration: configuration)
	}()

	struct Failure: Error {}

	// MARK: Places

	struct Place {
		var id: String
		var name: String
		var city: String
	}

	static func places(matching text: String, stopsOnly: Bool) async throws -> [Place] {
		var parts = URLComponents(string: "\(base)/tr/pointfinder")!
		parts.queryItems = [
			URLQueryItem(name: "query", value: text),
			URLQueryItem(name: "limit", value: "20"),
			URLQueryItem(name: "stopsOnly", value: stopsOnly ? "true" : "false"),
			URLQueryItem(name: "format", value: "json")
		]

		struct Answer: Decodable { var Points: [String?]? }

		let answer: Answer = try await send(URLRequest(url: parts.url!))

		return (answer.Points ?? []).compactMap { raw in
			// "33000037||Dresden|Postplatz|5657516|4621304|0||"; no city means Dresden.
			let fields = (raw ?? "").split(separator: "|", omittingEmptySubsequences: false).map(String.init)

			guard fields.count > 3, !fields[0].isEmpty, !fields[3].isEmpty, isPlace(fields[0], fields[1]) else { return nil }
			if stopsOnly && Int(fields[0]) == nil { return nil }

			return Place(id: fields[0], name: fields[3], city: fields[2].isEmpty ? "Dresden" : fields[2])
		}
	}

	/// Stops, addresses and sights, like the app (VvoPoint.Kind): no whole suburbs or towns, the router starts from none.
	private static func isPlace(_ id: String, _ type: String) -> Bool {
		if Int(id) != nil { return true }

		let id = id.lowercased()

		if ["streetid", "addressid", "buildingid", "poiid"].contains(where: id.hasPrefix) { return true }
		if ["coord", "suburbid", "placeid"].contains(where: id.hasPrefix) { return false }

		return ["poi", "address", "street", "stop"].contains(type.lowercased())
	}

	// MARK: Departures

	static func departures(stop: String, arrivals: Bool, lines: Set<String>) async throws -> [BoardRow] {
		struct Answer: Decodable { var Departures: [Item]? }
		struct Item: Decodable {
			var LineName: String?
			var Direction: String?
			var Platform: PlatformName?
			var Mot: String?
			var RealTime: String?
			var ScheduledTime: String?
			var State: String?
		}

		let answer: Answer = try await post("dm", [
			"stopid": stop, "limit": 60, "isarrival": arrivals, "shorttermchanges": true, "format": "json"
		])

		return (answer.Departures ?? []).compactMap { item -> BoardRow? in
			let live = date(item.RealTime)

			guard let time = live ?? date(item.ScheduledTime) else { return nil }

			let line = item.LineName ?? ""

			if !lines.isEmpty && !lines.contains(key(line)) { return nil }

			return BoardRow(
				line: line, mode: mode(item.Mot, nil), direction: (item.Direction ?? "").trimmingCharacters(in: .whitespaces),
				platform: item.Platform?.short ?? "", time: time, delay: delay(live, date(item.ScheduledTime)),
				isCancelled: item.State?.lowercased() == "cancelled")
		}
		.sorted { $0.time < $1.time }
	}

	/// A stop has a number, or on the map its DHID ("de:14612:243"); addresses and sights have other keys.
	static func isStop(_ id: String) -> Bool { Int(id) != nil || id.hasPrefix("de:") }

	/// "3, S 1" or "3 S 1" as the names to compare: case does not count, letters belong to the number after them (LineIndex.NamesIn).
	static func lineKeys(_ text: String?) -> Set<String> {
		var keys: Set<String> = []

		for part in (text ?? "").split(whereSeparator: { ",;".contains($0) }) {
			var name = ""

			for word in part.split(whereSeparator: \.isWhitespace) {
				name += key(String(word))

				if name.contains(where: \.isNumber) {
					keys.insert(name)
					name = ""
				}
			}

			if !name.isEmpty { keys.insert(name) }
		}

		return keys
	}

	private static func key(_ line: String) -> String { line.filter { !$0.isWhitespace }.uppercased() }

	// MARK: Journeys

	/// The next journeys, at least <c>wanted</c> where there are that many: the service answers with a few at a time.
	static func journeys(from: String, to: String, wanted: Int) async throws -> [BoardRow] {
		var rows = try await journeys(from: from, to: to, at: .now)

		for _ in 0..<2 {
			guard rows.count < wanted, let last = rows.last, !last.isOnFoot else { break }

			// What is there is worth showing when the second question fails.
			guard let more = try? await journeys(from: from, to: to, at: last.time.addingTimeInterval(TimeInterval(last.walk * 60 + 60))) else { break }

			let new = more.filter { $0.time > last.time }

			if new.isEmpty { break }

			rows += new
		}

		return rows
	}

	private static func journeys(from: String, to: String, at time: Date) async throws -> [BoardRow] {
		struct Answer: Decodable { var Routes: [Route]? }

		let answer: Answer = try await post("tr/trips", [
			"origin": from, "destination": to, "time": "/Date(\(Int(time.timeIntervalSince1970 * 1000))+0000)/",
			"isarrivaltime": false, "shorttermchanges": true,
			"standardSettings": [
				"maxChanges": "Unlimited", "walkingSpeed": "Normal", "footpathToStop": 5, "includeAlternativeStops": true, "extraCharge": "",
				"mot": ["Tram", "CityBus", "IntercityBus", "SuburbanRailway", "Train", "Cableway", "Ferry", "HailedSharedTaxi"]
			] as [String: Any],
			"mobilitySettings": [
				"mobilityRestriction": "None", "solidStairs": true, "escalators": true, "leastChange": false, "entrance": "Any"
			] as [String: Any]
		])

		let rows = (answer.Routes ?? []).compactMap { row($0, fromStop: isStop(from), toStop: isStop(to)) }.sorted { $0.time < $1.time }
		let rides = rows.filter { !$0.isOnFoot }

		return rides.isEmpty ? Array(rows.prefix(1)) : rides
	}

	private struct Route: Decodable {
		var RouteCancelled: Bool?
		var PartialRoutes: [Part]?
		var MapData: [String?]?

		/// The line of a walk, "Footpath|5657516|4621304|...": metres, in pairs.
		func path(_ part: Part) -> [[Double]] {
			guard let index = part.MapDataIndex, let lines = MapData, lines.indices.contains(index), let line = lines[index] else { return [] }

			let numbers = line.split(separator: "|").dropFirst().map { Double($0) ?? 0 }
			return stride(from: 0, to: numbers.count - 1, by: 2).map { [numbers[$0], numbers[$0 + 1]] }
		}
	}

	private struct Part: Decodable {
		var Duration: Int?
		var MapDataIndex: Int?
		var TripCancelled: Bool?
		var Mot: Vehicle?
		var RegularStops: [Stop]?

		/// Walks, waits and lifts are no rides (VvoTransferMapper.IsTransfer).
		var isRide: Bool {
			let type = Mot?.kind?.lowercased() ?? ""
			return type != "footpath" && type != "stayforconnection" && !type.hasPrefix("mobility") && RegularStops?.isEmpty == false
		}
	}

	private struct Vehicle: Decodable {
		var name: String?
		var kind: String?

		enum CodingKeys: String, CodingKey {
			case name = "Name"
			case kind = "Type"
		}
	}

	private struct Stop: Decodable {
		var Platform: PlatformName?
		var ArrivalTime: String?
		var ArrivalRealTime: String?
		var DepartureTime: String?
		var DepartureRealTime: String?
		var ArrivalState: String?
		var DepartureState: String?
	}

	/// JourneyFeasibility: a ride or one of its two stops is cancelled, or a vehicle leaves before the one before it arrives and
	/// does not wait for it.
	private static func isImpossible(_ parts: [Part]) -> Bool {
		var arrival: Date?
		var arrivalIsLive = false
		var waits = false

		for part in parts {
			guard part.isRide, let board = part.RegularStops?.first, let alight = part.RegularStops?.last else {
				waits = waits || part.Mot?.kind?.lowercased() == "stayforconnection"
				continue
			}

			if part.TripCancelled == true || board.DepartureState?.lowercased() == "cancelled" || alight.ArrivalState?.lowercased() == "cancelled" { return true }

			let live = date(board.DepartureRealTime)

			if !waits, arrivalIsLive || live != nil, let arrival, let leaves = live ?? date(board.DepartureTime), leaves < arrival { return true }

			arrivalIsLive = date(alight.ArrivalRealTime) != nil
			arrival = date(alight.ArrivalRealTime) ?? date(alight.ArrivalTime)
			waits = false
		}

		return false
	}

	/// The minutes between a place that is no stop and the road, the straight end of the walk's line: the VVO does not count
	/// them (VvoTransferMapper.OffRoad).
	private static func offRoad(_ point: [Double], _ road: [Double]) -> Int {
		Int((hypot(point[0] - road[0], point[1] - road[1]) / 1.11 / 60).rounded())
	}

	private static func row(_ route: Route, fromStop: Bool, toStop: Bool) -> BoardRow? {
		let parts = route.PartialRoutes ?? []

		if !parts.contains(where: \.isRide) {
			let path = parts.flatMap(route.path)
			var walk = parts.reduce(0) { $0 + max(0, $1.Duration ?? 0) }

			if walk == 0 { return nil }
			if !fromStop && path.count > 1 { walk += offRoad(path[0], path[1]) }
			if !toStop && path.count > 2 { walk += offRoad(path[path.count - 1], path[path.count - 2]) }

			return BoardRow.onFoot(walk)
		}

		guard let first = parts.firstIndex(where: \.isRide), let last = parts.lastIndex(where: \.isRide),
			let board = parts[first].RegularStops?.first, let alight = parts[last].RegularStops?.last else { return nil }

		let live = date(board.DepartureRealTime)

		guard let leaves = live ?? date(board.DepartureTime),
			let arrives = date(alight.ArrivalRealTime) ?? date(alight.ArrivalTime) else { return nil }

		var walk = parts[..<first].reduce(0) { $0 + max(0, $1.Duration ?? 0) }
		var walkAfter = parts[(last + 1)...].reduce(0) { $0 + max(0, $1.Duration ?? 0) }
		let start = first > 0 ? route.path(parts[0]) : []
		let end = last + 1 < parts.count ? route.path(parts[parts.count - 1]) : []

		if !fromStop && start.count > 1 { walk += offRoad(start[0], start[1]) }
		if !toStop && end.count > 1 { walkAfter += offRoad(end[end.count - 1], end[end.count - 2]) }

		let rides = parts.filter(\.isRide)

		return BoardRow(
			line: parts[first].Mot?.name ?? "", mode: mode(parts[first].Mot?.kind, parts[first].Mot?.name),
			platform: board.Platform?.short ?? "", time: leaves.addingTimeInterval(TimeInterval(-walk * 60)),
			delay: delay(live, date(board.DepartureTime)),
			isCancelled: route.RouteCancelled == true || isImpossible(parts),
			arrival: arrives.addingTimeInterval(TimeInterval(walkAfter * 60)), walk: walk,
			changes: rides.dropFirst().map { $0.Mot?.name ?? "" }.filter { !$0.isEmpty })
	}

	// MARK: Reading

	private struct PlatformName: Decodable {
		var name: String?
		var kind: String?

		enum CodingKeys: String, CodingKey {
			case name = "Name"
			case kind = "Type"
		}

		/// "Pl. 4", "Tr. 2": the short form every widget uses.
		var short: String {
			guard let name = name?.trimmingCharacters(in: .whitespaces), !name.isEmpty else { return "" }
			return "\(Words.text(kind?.lowercased() == "railtrack" ? "Tr." : "Pl.")) \(name)"
		}
	}

	static func post<T: Decodable>(_ path: String, _ body: [String: Any]) async throws -> T {
		var request = URLRequest(url: URL(string: "\(base)/\(path)")!)
		request.httpMethod = "POST"
		request.setValue("application/json; charset=utf-8", forHTTPHeaderField: "Content-Type")
		request.httpBody = try JSONSerialization.data(withJSONObject: body)
		return try await send(request)
	}

	private struct Envelope: Decodable {
		struct State: Decodable { var Code: String? }
		var Status: State?
	}

	private static func send<T: Decodable>(_ request: URLRequest) async throws -> T {
		let (data, response) = try await session.data(for: request)

		guard (response as? HTTPURLResponse)?.statusCode == 200 else { throw Failure() }

		// An error comes as an ordinary answer without rows; it must not pass for "no departures".
		if let code = try JSONDecoder().decode(Envelope.self, from: data).Status?.Code?.lowercased(), code != "ok", code != "nodata" { throw Failure() }

		return try JSONDecoder().decode(T.self, from: data)
	}

	/// "/Date(1512770460000+0100)/": the milliseconds are UTC, the offset only says where.
	private static func date(_ text: String?) -> Date? {
		guard let text, text.hasPrefix("/Date("), let value = Double(text.dropFirst(6).prefix(while: \.isNumber)) else { return nil }
		return Date(timeIntervalSince1970: value / 1000)
	}

	private static func delay(_ live: Date?, _ planned: Date?) -> Int? {
		guard let live, let planned else { return nil }
		return Int((live.timeIntervalSince(planned) / 60).rounded())
	}

	/// VvoModeMapper.MapMode.
	private static func mode(_ type: String?, _ name: String?) -> BoardRow.Mode {
		let kind = type?.lowercased() ?? ""
		let words = "\(kind) \(name?.lowercased() ?? "")"

		if kind == "footpath" { return .walk }
		if kind == "alita" || kind == "hailedsharedtaxi" { return .onDemand }
		if words.contains("tram") { return .tram }
		if words.contains("bus") { return .bus }
		if words.contains("s-bahn") || words.contains("suburban") || kind == "rapidtransit" { return .suburban }
		if kind == "train" { return .train }
		if words.contains("ferry") { return .ferry }
		if words.contains("cableway") || words.contains("cablecar") || words.contains("cable car") { return .cableCar }
		return .other
	}
}

/// The words of the widgets (Strings/*.strings; the English text is the key) and their clock.
enum Words {
	static func text(_ key: String) -> String { Bundle.main.localizedString(forKey: key, value: key, table: nil) }

	static func text(_ key: String, _ value: String) -> String { String(format: text(key), value) }

	private static let clock: DateFormatter = {
		let formatter = DateFormatter()
		formatter.locale = Locale(identifier: "en_US_POSIX")
		formatter.timeZone = TimeZone(identifier: "Europe/Berlin")
		formatter.dateFormat = "HH:mm"
		return formatter
	}()

	static func time(_ date: Date) -> String { clock.string(from: date) }

	static func duration(_ minutes: Int) -> String {
		minutes >= 60 ? String(format: "%d h %02d min", minutes / 60, minutes % 60) : "\(max(0, minutes)) min"
	}
}
