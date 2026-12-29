import CoreLocation
import Foundation

/// A stop near the device, and how far it is.
struct NearStop: Codable, Equatable {
	var id: String
	var name: String
	var city: String
	var meters: Int

	var place: BoardService.Place { BoardService.Place(id: id, name: name, city: city) }
}

/// Where the device was, kept for the times iOS gives a widget no position: to about 100 m, a widget needs no better one.
struct Fix: Codable {
	var latitude: Double
	var longitude: Double
	var at: Date
	/// Precise location is off for the app: the position may be kilometres away.
	var isRough: Bool

	var rounded: Fix { Fix(latitude: (latitude * 1000).rounded() / 1000, longitude: (longitude * 1000).rounded() / 1000, at: at, isRough: isRough) }

	func meters(to other: Fix) -> Double {
		CLLocation(latitude: latitude, longitude: longitude).distance(from: CLLocation(latitude: other.latitude, longitude: other.longitude))
	}

	private static let store = "position"

	static var kept: Fix? { UserDefaults.standard.data(forKey: store).flatMap { try? JSONDecoder().decode(Fix.self, from: $0) } }

	func keep() {
		if let data = try? JSONEncoder().encode(rounded) { UserDefaults.standard.set(data, forKey: Fix.store) }
	}
}

/// One coarse position per load, never a running one. iOS answers only a widget that is, or just was, on the screen; else the
/// last known position stands in and the widget says from when it is.
@MainActor
final class Locator: NSObject, CLLocationManagerDelegate {
	enum Answer {
		case found(Fix)
		/// Location is off, or not allowed for the app or its widgets.
		case off
		case unknown
	}

	private let manager = CLLocationManager()
	private var waiting: CheckedContinuation<CLLocation?, Never>?

	static func find() async -> Answer { await Locator().find() }

	private func find() async -> Answer {
		guard manager.isAuthorizedForWidgetUpdates else { return .off }

		var location = manager.location

		if location.map({ $0.timestamp.timeIntervalSinceNow < -180 || $0.horizontalAccuracy > 200 }) ?? true {
			location = await ask() ?? location
		}

		let kept = Fix.kept

		if let location, location.horizontalAccuracy >= 0, location.timestamp > (kept?.at ?? .distantPast) {
			let fix = Fix(latitude: location.coordinate.latitude, longitude: location.coordinate.longitude, at: location.timestamp,
				isRough: location.horizontalAccuracy > 500)
			fix.keep()
			return .found(fix)
		}

		return kept.map { .found($0) } ?? .unknown
	}

	private func ask() async -> CLLocation? {
		await withCheckedContinuation { continuation in
			waiting = continuation
			manager.delegate = self
			manager.desiredAccuracy = kCLLocationAccuracyHundredMeters
			manager.requestLocation()

			// A widget has little time to load: better an older position than none of it left for the request.
			Task {
				try? await Task.sleep(for: .seconds(6))
				finish(nil)
			}
		}
	}

	private func finish(_ location: CLLocation?) {
		waiting?.resume(returning: location)
		waiting = nil
	}

	nonisolated func locationManager(_ manager: CLLocationManager, didUpdateLocations locations: [CLLocation]) {
		let location = locations.last
		Task { @MainActor in finish(location) }
	}

	nonisolated func locationManager(_ manager: CLLocationManager, didFailWithError error: Error) {
		Task { @MainActor in finish(nil) }
	}
}

/// WGS84 to the metric grid of the VVO (Gauss-Krueger zone 4, DHDN), with the numbers of VvoCoordinateConverter.
enum VvoGrid {
	static func point(latitude: Double, longitude: Double) -> (easting: Double, northing: Double) {
		let radian = Double.pi / 180

		// Geographic to geocentric (WGS84).
		let a = 6378137.0
		let e2 = 0.00669437999014
		let lat = latitude * radian
		let lon = longitude * radian
		let n = a / (1 - e2 * sin(lat) * sin(lat)).squareRoot()

		// To the DHDN datum: the seven parameters backwards.
		let x = n * cos(lat) * cos(lon) - 598.1
		let y = n * cos(lat) * sin(lon) - 73.7
		let z = n * (1 - e2) * sin(lat) - 418.2
		let second = radian / 3600
		let rx = 0.202 * second
		let ry = 0.045 * second
		let rz = -2.455 * second
		let scale = 1 - 6.7e-6
		let u = scale * (x + rz * y - ry * z)
		let v = scale * (y - rz * x + rx * z)
		let w = scale * (z + ry * x - rx * y)

		// Back to geographic, on the Bessel ellipsoid.
		let ba = 6377397.155
		let f = 1 / 299.1528128
		let be2 = f * (2 - f)
		let p = (u * u + v * v).squareRoot()
		var phi = atan2(w, p * (1 - be2))

		for _ in 0..<4 {
			let radius = ba / (1 - be2 * sin(phi) * sin(phi)).squareRoot()
			phi = atan2(w + be2 * radius * sin(phi), p)
		}

		// Transverse Mercator around 12 degrees east.
		let l = atan2(v, u) - 12 * radian
		let third = f / (2 - f)
		let t2 = third * third
		let t3 = t2 * third
		let arc = ba / (1 + third) * (1 + t2 / 4) * (phi
			- (3 * third / 2 - 9 * t3 / 16) * sin(2 * phi)
			+ (15 * t2 / 16) * sin(4 * phi)
			- (35 * t3 / 48) * sin(6 * phi))
		let c = cos(phi)
		let t = tan(phi) * tan(phi)
		let eta = be2 / (1 - be2) * c * c
		let normal = ba / (1 - be2 * sin(phi) * sin(phi)).squareRoot()
		let lc = l * c
		let lc2 = lc * lc
		let east = normal * lc * (1 + lc2 / 6 * (1 - t + eta) + lc2 * lc2 / 120 * (5 - 18 * t + t * t))
		let north = arc + normal * tan(phi) * lc2 / 2 * (1 + lc2 / 12 * (5 - t + 9 * eta))

		return (4_500_000 + east, north)
	}
}

extension BoardService {
	/// The stops around a position, nearest first (VvoNetworkProvider.GetNearbyStopsAsync).
	static func stops(around fix: Fix, radius: Int) async throws -> [NearStop] {
		// Far outside the zone the grid means nothing, and there is no stop of the VVO either.
		guard (46...56).contains(fix.latitude), (9...16).contains(fix.longitude) else { return [] }

		struct Answer: Decodable { var Pins: [String?]? }

		let here = VvoGrid.point(latitude: fix.latitude, longitude: fix.longitude)
		let reach = Double(radius)

		func meters(_ value: Double) -> String { String(Int(value.rounded())) }

		let answer: Answer = try await post("map/pins", [
			"swlat": meters(here.northing - reach), "swlng": meters(here.easting - reach),
			"nelat": meters(here.northing + reach), "nelng": meters(here.easting + reach),
			"pintypes": ["Stop"], "format": "json"
		])

		return (answer.Pins ?? []).compactMap { pin -> NearStop? in
			// "de:14612:243|||Postplatz|5657516|4621304||"; no city means Dresden. The grid is metric: a distance is a distance.
			let fields = (pin ?? "").split(separator: "|", omittingEmptySubsequences: false).map(String.init)

			guard fields.count > 5, isStop(fields[0]), !fields[3].isEmpty, let one = Double(fields[4]), let other = Double(fields[5]) else { return nil }

			let away = hypot(max(one, other) - here.northing, min(one, other) - here.easting)

			if away > reach { return nil }

			return NearStop(id: oneId(fields[0]), name: fields[3], city: fields[2].isEmpty ? "Dresden" : fields[2], meters: Int(away.rounded()))
		}
		.sorted { $0.meters < $1.meters }
	}

	/// The number everything but the map names a Saxon stop by (VvoZonePlans.OneId): "de:14612:37" is 33000037.
	private static func oneId(_ id: String) -> String {
		let parts = id.split(separator: ":")

		guard parts.count == 3, parts[0] == "de", ["14612", "14625", "14627", "14628"].contains(parts[1]), let number = Int(parts[2]) else { return id }

		return String(33_000_000 + number)
	}

	/// The next departures of the nearest stops, stop by stop. <c>onlyNearest</c>: of the first one that has any.
	static func departures(around fix: Fix, radius: Int, count: Int, onlyNearest: Bool, lines: Set<String>) async throws -> [BoardRow] {
		let stops = try await BoardService.stops(around: fix, radius: radius)

		@Sendable func board(_ stop: NearStop) async throws -> [BoardRow] {
			// All that the pictures of one load can reach, not a number: at a busy stop a dozen are gone after six minutes.
			let reach = Date.now.addingTimeInterval(75 * 60)

			return try await departures(stop: stop.id, arrivals: false, lines: lines).enumerated().filter { $0.offset < 6 || $0.element.time < reach }.map { item in
				var row = item.element
				row.near = stop
				return row
			}
		}

		if onlyNearest {
			var hasAnswer = stops.isEmpty

			for stop in stops.prefix(3) {
				guard let rows = try? await board(stop) else { continue }
				if !rows.isEmpty { return rows }
				hasAnswer = true
			}

			if !hasAnswer { throw Failure() }

			return []
		}

		let chosen = Array(stops.prefix(count))
		var boards = [[BoardRow]?](repeating: nil, count: chosen.count)

		await withTaskGroup(of: (Int, [BoardRow]?).self) { group in
			for (index, stop) in chosen.enumerated() {
				group.addTask { (index, try? await board(stop)) }
			}

			for await (index, rows) in group { boards[index] = rows }
		}

		// One stop that fails is left out; all of them failing is no "no departures".
		if !chosen.isEmpty && boards.allSatisfy({ $0 == nil }) { throw Failure() }

		return boards.flatMap { $0 ?? [] }
	}
}
