import AppIntents
import SwiftUI
import WidgetKit

struct DeparturesWidget: Widget {
	var body: some WidgetConfiguration {
		AppIntentConfiguration(kind: "departures", intent: DeparturesSettings.self, provider: DeparturesProvider()) { BoardView(entry: $0) }
			.configurationDisplayName("Departures")
			.description("The next departures or arrivals of a stop.")
			.supportedFamilies(BoardView.families)
			.contentMarginsDisabled()
	}
}

struct RouteWidget: Widget {
	var body: some WidgetConfiguration {
		AppIntentConfiguration(kind: "route", intent: RouteSettings.self, provider: RouteProvider()) { BoardView(entry: $0) }
			.configurationDisplayName("Route")
			.description("The next journeys from A to B.")
			.supportedFamilies(BoardView.families)
			.contentMarginsDisabled()
	}
}

struct NearbyWidget: Widget {
	var body: some WidgetConfiguration {
		AppIntentConfiguration(kind: "nearby", intent: NearbySettings.self, provider: NearbyProvider()) { BoardView(entry: $0) }
			.configurationDisplayName("Departures nearby")
			.description("The next departures of the stops around you.")
			.supportedFamilies(BoardView.families)
			.contentMarginsDisabled()
	}
}

struct NearbyStopsWidget: Widget {
	var body: some WidgetConfiguration {
		AppIntentConfiguration(kind: "nearbystops", intent: NearbyStopsSettings.self, provider: NearbyStopsProvider()) { BoardView(entry: $0) }
			.configurationDisplayName("Stops nearby")
			.description("The stops around you and how far they are.")
			.supportedFamilies([.systemSmall, .systemMedium, .systemLarge])
			.contentMarginsDisabled()
	}
}

// MARK: Timeline

struct BoardEntry: TimelineEntry {
	var date: Date
	var title = ""
	var rows: [BoardRow] = []
	var asOf: Date?
	var isStale = false
	/// The minutes to go are only said while there is an entry for every minute; the clock times always hold.
	var counts = true
	/// Instead of rows: what to do, or that there is nothing.
	var note: String?
	var link: URL?
	var isNearby = false
	/// Room for one stop only: its name is the title.
	var isOneStop = false
	/// Set when the position is an old one: from when it is.
	var located: Date?
	var isRough = false
}

/// Loads a board and spreads it over time: a widget is a row of pictures made in advance, so it goes on by itself, without the
/// app and without the network, until iOS lets it load again (40 to 70 times a day for a widget one looks at often).
enum BoardTimeline {
	/// The most rows any size shows (of one stop, of several), with some to spare.
	static let most = 20
	private static let mostOfEach = 12
	private static let minutes = 40
	private static let interval: TimeInterval = 25 * 60

	/// iOS gives a widget little time to load, and nobody waits for one: after this the kept board stands in.
	private static let patience: TimeInterval = 15

	static func make(
		_ key: String, _ entry: BoardEntry, none: String, around: Fix? = nil, load: @escaping @Sendable () async throws -> [BoardRow]
	) async -> Timeline<BoardEntry> {
		let now = Date.now
		var board: Board

		do {
			board = Board(rows: try await inTime(load), asOf: now, around: around?.rounded)
		} catch {
			// Offline: the times known last, said to be old. Not those of another district.
			let kept = Board.load(key)
			let hasMoved = around.flatMap { here in kept?.around.map { here.meters(to: $0) > 300 } } ?? false

			board = kept.flatMap { hasMoved ? nil : $0 } ?? Board(rows: [], asOf: now, around: around?.rounded)
			board.isStale = true
			board.failures = (kept?.failures ?? 0) + 1
		}

		board.save(key)

		if let walk = board.rows.first, walk.isOnFoot {
			var picture = entry
			picture.asOf = board.asOf
			picture.isStale = board.isStale
			picture.note = Words.text("Walk %@", Words.duration(walk.walk))
			return Timeline(entries: [picture], policy: .after(now.addingTimeInterval(3 * 3600)))
		}

		func picture(_ date: Date, counts: Bool) -> BoardEntry {
			var picture = entry
			picture.date = date
			picture.rows = cut(board.upcoming(at: date), entry.isNearby && !entry.isOneStop ? mostOfEach : most)
			picture.asOf = board.asOf
			picture.isStale = board.isStale
			picture.counts = counts
			// That the known ones have left does not mean that there are none.
			picture.note = picture.rows.isEmpty ? Words.text(board.isStale || !board.rows.isEmpty ? "Not updated" : none) : nil

			if entry.isOneStop, let stop = picture.rows.first?.near {
				picture.title = stop.name
				picture.link = Links.board(stop.place)
			}

			return picture
		}

		// Stops do not move: one picture will do.
		if board.rows.first?.isStop == true { return Timeline(entries: [picture(now, counts: true)], policy: .after(now.addingTimeInterval(interval))) }

		let minute = Date(timeIntervalSince1970: (now.timeIntervalSince1970 / 60).rounded(.down) * 60)
		let counted = minute.addingTimeInterval(TimeInterval(minutes * 60))

		var entries = [picture(now, counts: true)]
		entries += (1..<minutes).map { picture(minute.addingTimeInterval(TimeInterval($0 * 60)), counts: true) }

		// Later on only when a row is gone, in case iOS makes the widget wait.
		let gone = Set(board.rows.map { $0.time.addingTimeInterval(60) }.filter { $0 > counted })
		entries += ([counted] + gone.sorted()).map { picture($0, counts: false) }

		return Timeline(entries: entries, policy: .after(reload(board, now, isNearby: entry.isNearby)))
	}

	private static func inTime(_ load: @escaping @Sendable () async throws -> [BoardRow]) async throws -> [BoardRow] {
		try await withThrowingTaskGroup(of: [BoardRow].self) { group in
			group.addTask { try await load() }
			group.addTask {
				try await Task.sleep(for: .seconds(patience))
				throw BoardService.Failure()
			}

			defer { group.cancelAll() }
			return try await group.next() ?? []
		}
	}

	/// The rows a picture carries: the first ones, or the first ones of every stop.
	private static func cut(_ rows: [BoardRow], _ most: Int) -> [BoardRow] {
		var kept: [String: Int] = [:]

		return rows.filter { row in
			kept[row.near?.id ?? "", default: 0] += 1
			return kept[row.near?.id ?? "", default: 0] <= most
		}
	}

	private static func reload(_ board: Board, _ now: Date, isNearby: Bool) -> Date {
		// 10, 20, 40, then every 60 minutes: asking in vain uses up the day's reloads.
		if board.isStale { return now.addingTimeInterval(min(60, 10 * pow(2, Double((board.failures ?? 1) - 1))) * 60) }

		var usual = now.addingTimeInterval(interval)

		if !isNearby {
			// Nothing for more than an hour (at night): not before it gets interesting.
			guard let next = board.upcoming(at: now).first?.time else { return now.addingTimeInterval(60 * 60) }

			usual = max(usual, min(next.addingTimeInterval(-45 * 60), now.addingTimeInterval(3 * 3600)))
		}

		// Before a stop runs out: the service names 60 at the most, at a hub that is little more than half an hour.
		let last = Dictionary(grouping: board.rows) { $0.near?.id ?? "" }.values.map { $0[max(0, $0.count - 3)].time }.min()

		return max(now.addingTimeInterval(15 * 60), min(usual, last ?? usual))
	}

	/// The gallery: made-up times, no request.
	static func sample(_ route: Bool) -> BoardEntry {
		let now = Date.now
		func at(_ minutes: Int) -> Date { now.addingTimeInterval(TimeInterval(minutes * 60)) }

		let rows = route
			? [
				BoardRow(line: "3", mode: .tram, platform: "", time: at(4), delay: 0, arrival: at(21)),
				BoardRow(line: "S1", mode: .suburban, platform: "", time: at(11), delay: 2, arrival: at(30), changes: ["7"]),
				BoardRow(line: "62", mode: .bus, platform: "", time: at(19), delay: 0, arrival: at(41), changes: ["8"]),
				BoardRow(line: "3", mode: .tram, platform: "", time: at(24), delay: 0, arrival: at(41))
			]
			: [
				BoardRow(line: "7", mode: .tram, direction: "Weixdorf", time: at(2), delay: 0),
				BoardRow(line: "3", mode: .tram, direction: "Coschütz", time: at(4), delay: 2),
				BoardRow(line: "S1", mode: .suburban, direction: "Meißen Triebischtal", time: at(9), delay: 0),
				BoardRow(line: "66", mode: .bus, direction: "Freital", time: at(12), delay: 0),
				BoardRow(line: "8", mode: .tram, direction: "Hellerau", time: at(14), delay: 1),
				BoardRow(line: "3", mode: .tram, direction: "Wilder Mann", time: at(17), delay: 0)
			]

		return BoardEntry(date: now, title: route ? "Hauptbahnhof → Albertplatz" : "Hauptbahnhof", rows: rows, asOf: now)
	}

	private static let around = [
		NearStop(id: "33000037", name: "Postplatz", city: "Dresden", meters: 120),
		NearStop(id: "33000005", name: "Altmarkt", city: "Dresden", meters: 340),
		NearStop(id: "33000007", name: "Prager Straße", city: "Dresden", meters: 480)
	]

	static func sampleNearby(_ isOneStop: Bool) -> BoardEntry {
		var sample = BoardTimeline.sample(false)
		let all = sample.rows

		sample.rows = around.prefix(isOneStop ? 1 : 3).enumerated().flatMap { index, stop -> [BoardRow] in
			all.dropFirst(isOneStop ? 0 : index * 2).prefix(isOneStop ? 6 : 2).map { row in
				var row = row
				row.near = stop
				return row
			}
		}
		sample.title = isOneStop ? around[0].name : Words.text("Departures nearby")
		sample.isNearby = true
		sample.isOneStop = isOneStop
		return sample
	}

	static func sampleStops() -> BoardEntry {
		BoardEntry(date: .now, title: Words.text("Stops nearby"), rows: around.map(BoardRow.stop), asOf: .now, isNearby: true)
	}

	/// A timeline around the device, or why there is none.
	static func nearby(_ key: String, title: String, isOneStop: Bool = false, none: String, load: @escaping @Sendable (Fix) async throws -> [BoardRow]) async -> Timeline<BoardEntry> {
		var entry = BoardEntry(date: .now, title: title, link: Links.make("departures", []), isNearby: true, isOneStop: isOneStop)

		switch await Locator.find() {
		case .found(let fix):
			if fix.at.timeIntervalSinceNow < -15 * 60 { entry.located = fix.at }
			entry.isRough = fix.isRough
			return await make(key, entry, none: none, around: fix) { try await load(fix) }
		case .off:
			// Location mostly stays off once it is: the arrow asks again at once.
			entry.note = Words.text("Location is off. The Departures widget works without it.")
			return Timeline(entries: [entry], policy: .after(.now.addingTimeInterval(3 * 3600)))
		case .unknown:
			entry.note = Words.text("Location not available right now")
		}

		return Timeline(entries: [entry], policy: .after(.now.addingTimeInterval(interval)))
	}
}

struct DeparturesProvider: AppIntentTimelineProvider {
	func placeholder(in context: Context) -> BoardEntry { BoardTimeline.sample(false) }

	func snapshot(for settings: DeparturesSettings, in context: Context) async -> BoardEntry {
		if context.isPreview || settings.stop == nil { return BoardTimeline.sample(false) }
		return await timeline(for: settings, in: context).entries[0]
	}

	func timeline(for settings: DeparturesSettings, in context: Context) async -> Timeline<BoardEntry> {
		guard let stop = settings.stop?.place else {
			let hint = BoardEntry(date: .now, title: Words.text("Departures"), note: Words.text("Touch and hold, then choose a stop under “Edit Widget”"))
			return Timeline(entries: [hint], policy: .never)
		}

		let arrivals = settings.kind == .arrivals
		let lines = BoardService.lineKeys(settings.lines)
		let title = arrivals ? Words.text("Arrivals: %@", stop.name) : stop.name
		let key = "board.\(stop.id).\(arrivals).\(lines.sorted().joined(separator: ","))"

		let link = Links.make("departures", Links.place("at", stop) + (arrivals ? [URLQueryItem(name: "mode", value: "arr")] : []))

		return await BoardTimeline.make(key, BoardEntry(date: .now, title: title, link: link), none: arrivals ? "No arrivals" : "No departures") {
			try await BoardService.departures(stop: stop.id, arrivals: arrivals, lines: lines)
		}
	}
}

struct RouteProvider: AppIntentTimelineProvider {
	func placeholder(in context: Context) -> BoardEntry { BoardTimeline.sample(true) }

	func snapshot(for settings: RouteSettings, in context: Context) async -> BoardEntry {
		if context.isPreview || settings.from == nil || settings.to == nil { return BoardTimeline.sample(true) }
		return await timeline(for: settings, in: context).entries[0]
	}

	func timeline(for settings: RouteSettings, in context: Context) async -> Timeline<BoardEntry> {
		guard let from = settings.from?.place, let to = settings.to?.place else {
			let hint = BoardEntry(date: .now, title: Words.text("Route"), note: Words.text("Touch and hold, then choose start and destination under “Edit Widget”"))
			return Timeline(entries: [hint], policy: .never)
		}

		let link = Links.make("plan", Links.place("from", from) + Links.place("to", to) + [URLQueryItem(name: "search", value: "1")])
		let entry = BoardEntry(date: .now, title: "\(from.name) → \(to.name)", link: link)
		let wanted = context.family == .systemLarge ? 8 : 5

		return await BoardTimeline.make("route.\(from.id).\(to.id)", entry, none: "No journeys") {
			try await BoardService.journeys(from: from.id, to: to.id, wanted: wanted)
		}
	}
}

struct NearbyProvider: AppIntentTimelineProvider {
	func placeholder(in context: Context) -> BoardEntry { BoardTimeline.sampleNearby(isOneStop(context)) }

	func snapshot(for settings: NearbySettings, in context: Context) async -> BoardEntry {
		if context.isPreview { return BoardTimeline.sampleNearby(isOneStop(context)) }
		return await timeline(for: settings, in: context).entries[0]
	}

	func timeline(for settings: NearbySettings, in context: Context) async -> Timeline<BoardEntry> {
		let lines = BoardService.lineKeys(settings.lines)
		let onlyNearest = isOneStop(context)
		let (stops, radius) = (settings.stops, settings.radius)
		let key = "nearby.\(onlyNearest ? 1 : stops).\(radius).\(lines.sorted().joined(separator: ","))"

		return await BoardTimeline.nearby(
			key, title: Words.text("Departures nearby"), isOneStop: onlyNearest, none: Words.text("No departures within %@ m", "\(radius)")
		) { fix in
			try await BoardService.departures(around: fix, radius: radius, count: stops, onlyNearest: onlyNearest, lines: lines)
		}
	}

	private func isOneStop(_ context: Context) -> Bool { context.family != .systemMedium && context.family != .systemLarge }
}

struct NearbyStopsProvider: AppIntentTimelineProvider {
	func placeholder(in context: Context) -> BoardEntry { BoardTimeline.sampleStops() }

	func snapshot(for settings: NearbyStopsSettings, in context: Context) async -> BoardEntry {
		if context.isPreview { return BoardTimeline.sampleStops() }
		return await timeline(for: settings, in: context).entries[0]
	}

	func timeline(for settings: NearbyStopsSettings, in context: Context) async -> Timeline<BoardEntry> {
		let radius = settings.radius

		return await BoardTimeline.nearby("nearbystops.\(radius)", title: Words.text("Stops nearby"), none: Words.text("No stop within %@ m", "\(radius)")) { fix in
			try await BoardService.stops(around: fix, radius: radius).prefix(BoardTimeline.most).map(BoardRow.stop)
		}
	}
}

/// Links of the app's external contract (docs/EXTERNAL_CONTRACT.md).
private enum Links {
	static func make(_ command: String, _ items: [URLQueryItem]) -> URL? {
		var parts = URLComponents()
		parts.scheme = "ddjourneys"
		parts.host = command
		parts.queryItems = items
		return parts.url
	}

	static func board(_ stop: BoardService.Place) -> URL? { make("departures", place("at", stop)) }

	/// The name stands beside the stop: with another provider chosen in the app the name is looked up.
	static func place(_ key: String, _ place: BoardService.Place) -> [URLQueryItem] {
		if !BoardService.isStop(place.id) { return [URLQueryItem(name: key, value: "\(place.city) \(place.name)")] }

		return [URLQueryItem(name: key, value: place.name), URLQueryItem(name: "\(key).stop", value: "vvo:\(place.id)")]
	}
}

// MARK: Views

struct BoardView: View {
	static let families: [WidgetFamily] = [
		.systemSmall, .systemMedium, .systemLarge, .accessoryRectangular, .accessoryInline, .accessoryCircular
	]

	let entry: BoardEntry

	@Environment(\.widgetFamily) private var family

	var body: some View {
		content
			.widgetURL(entry.link)
			.containerBackground(for: .widget) { family.isOnLockScreen ? Color.clear : Color(uiColor: .systemBackground) }
	}

	@ViewBuilder
	private var content: some View {
		switch family {
		case .accessoryInline: InlineBoard(entry: entry)
		case .accessoryCircular: CircularBoard(entry: entry)
		case .accessoryRectangular: RectangularBoard(entry: entry)
		default: HomeBoard(entry: entry, isSmall: family == .systemSmall)
		}
	}
}

private extension WidgetFamily {
	var isOnLockScreen: Bool { self == .accessoryInline || self == .accessoryCircular || self == .accessoryRectangular }
}

private struct HomeBoard: View {
	let entry: BoardEntry
	let isSmall: Bool

	/// Room for one row; grows with the text size, so fewer rows fit instead of cut ones.
	@ScaledMetric(relativeTo: .subheadline) var line: CGFloat = 25
	@ScaledMetric(relativeTo: .subheadline) var pair: CGFloat = 38

	@Environment(\.colorScheme) private var scheme

	var body: some View {
		VStack(alignment: .leading, spacing: 4) {
			HStack(spacing: 6) {
				Text(entry.title).font((isSmall ? Font.footnote : Font.subheadline).weight(.semibold)).lineLimit(1).widgetAccentable()
				Spacer(minLength: 0)

				if let asOf = entry.asOf {
					if !isSmall || entry.isOld {
						Text(entry.age)
							.font(.caption2)
							.foregroundStyle(entry.isOld ? AnyShapeStyle(Palette.late(scheme)) : AnyShapeStyle(.secondary))
							.lineLimit(1)
							.layoutPriority(1)
							.accessibilityLabel(entry.isOld ? entry.age : Words.text("Updated %@", Words.time(asOf)))
					}
				}

				if entry.asOf != nil || entry.isNearby {
					Button(intent: RefreshIntent()) {
						Image(systemName: "arrow.clockwise").font(.caption.weight(.semibold)).foregroundStyle(.secondary)
							.frame(width: 28, height: 24, alignment: .trailing)
							.contentShape(Rectangle())
					}
					.buttonStyle(.plain)
					.accessibilityLabel(Words.text("Refresh"))
				}
			}

			if let note = entry.note {
				Text(note).font(.footnote).foregroundStyle(.secondary).frame(maxWidth: .infinity, maxHeight: .infinity)
			} else if entry.rows.first?.isStop == true || entry.isNearby && !isSmall {
				NearbyRows(entry: entry, line: line)
			} else {
				rows
			}
		}
		.padding(.horizontal, 14)
		.padding(.vertical, 10)
	}

	/// As many rows as fit, spread over the height: no empty strip at the end.
	private var rows: some View {
		GeometryReader { space in
			let isPair = isSmall || entry.rows.first?.arrival != nil
			let height = isPair ? pair : line
			let fitting = max(1, Int(space.size.height / height))
			let rows = Array(entry.rows.prefix(fitting))
			let shown = Array(rows.enumerated())
			let columns = Columns(rows)

			VStack(spacing: 0) {
				ForEach(shown, id: \.offset) { _, row in
					Group {
						if isSmall {
							SmallRow(row: row, now: entry.counts ? entry.date : nil, columns: columns)
						} else if row.arrival != nil {
							JourneyRow(row: row, now: entry.counts ? entry.date : nil, columns: columns)
						} else {
							DepartureRow(row: row, now: entry.counts ? entry.date : nil, columns: columns)
						}
					}
					.frame(height: min(space.size.height / CGFloat(max(1, rows.count)), height * 1.4))
					.accessibilityElement(children: .combine)
				}
			}
			.frame(maxHeight: .infinity, alignment: .top)
		}
		.invalidatableContent()
	}
}

/// Stops with their departures under them, or the stops alone. Every line leads to its stop (a small widget has one link only).
private struct NearbyRows: View {
	let entry: BoardEntry
	let line: CGFloat

	private struct StopGroup {
		var stop: NearStop
		var rows: [BoardRow]
	}

	private struct Line: Identifiable {
		var id: Int
		var stop: NearStop
		var row: BoardRow?
	}

	var body: some View {
		GeometryReader { space in
			let fitting = max(1, Int(space.size.height / line))
			let shown = lines(fitting)
			let columns = Columns(shown.compactMap(\.row))
			let height = min(space.size.height / CGFloat(max(1, shown.count)), line * 1.4)

			VStack(spacing: 0) {
				ForEach(shown) { item in
					Link(destination: Links.board(item.stop.place) ?? URL(string: "ddjourneys://departures")!) {
						if let row = item.row {
							DepartureRow(row: row, now: entry.counts ? entry.date : nil, columns: columns)
						} else {
							StopLine(stop: item.stop, isHeading: entry.rows.first?.isStop != true)
						}
					}
					.frame(height: height)
					.accessibilityElement(children: .combine)
				}
			}
			.frame(maxHeight: .infinity, alignment: .top)
		}
		.invalidatableContent()
	}

	/// As many stops as have room for a departure each; what room is left goes round, nearest stop first.
	private func lines(_ fitting: Int) -> [Line] {
		var groups: [StopGroup] = []

		for row in entry.rows {
			guard let stop = row.near else { continue }

			if groups.last?.stop.id != stop.id { groups.append(StopGroup(stop: stop, rows: [])) }
			if !row.isStop { groups[groups.count - 1].rows.append(row) }
		}

		var lines: [Line] = []

		if groups.first?.rows.isEmpty == true {
			for group in groups.prefix(fitting) { lines.append(Line(id: lines.count, stop: group.stop)) }
			return lines
		}

		groups = Array(groups.prefix(max(1, fitting / 2)))

		var counts = groups.map { _ in 1 }
		var left = fitting - 2 * groups.count

		while left > 0, let next = groups.indices.filter({ counts[$0] < groups[$0].rows.count }).min(by: { counts[$0] < counts[$1] }) {
			counts[next] += 1
			left -= 1
		}

		for (group, count) in zip(groups, counts) {
			lines.append(Line(id: lines.count, stop: group.stop))
			for row in group.rows.prefix(count) { lines.append(Line(id: lines.count, stop: group.stop, row: row)) }
		}

		return lines
	}
}

private struct StopLine: View {
	let stop: NearStop
	let isHeading: Bool

	var body: some View {
		HStack(spacing: 6) {
			Text(stop.name).font(isHeading ? .caption.weight(.semibold) : .subheadline).lineLimit(1)
			Spacer(minLength: 0)
			Text("\(stop.meters) m").font(.caption2).monospacedDigit().foregroundStyle(.secondary).fixedSize()
		}
		.contentShape(Rectangle())
	}
}

/// The widest delay and platform of the rows shown: every row keeps that much room, so times and platforms stand in columns.
private struct Columns {
	let note: String
	let platform: String

	init(_ rows: [BoardRow]) {
		note = rows.compactMap(\.note).max { $0.count < $1.count } ?? ""
		platform = rows.map(\.platform).max { $0.count < $1.count } ?? ""
	}
}

private struct DepartureRow: View {
	let row: BoardRow
	let now: Date?
	let columns: Columns

	var body: some View {
		HStack(spacing: 6) {
			LineChip(row: row)

			Text(row.direction).font(.subheadline).lineLimit(1).minimumScaleFactor(0.8).frame(maxWidth: .infinity, alignment: .leading)

			if !columns.platform.isEmpty {
				Text(columns.platform).hidden()
					.overlay(alignment: .leading) { Text(row.platform).foregroundStyle(.secondary).fixedSize() }
					.font(.caption2)
					.lineLimit(1)
					.fixedSize()
			}

			TimeText(row: row, widest: columns.note).layoutPriority(1)
			Countdown(row: row, now: now).frame(width: 44, alignment: .trailing)
		}
	}
}

private struct JourneyRow: View {
	let row: BoardRow
	let now: Date?
	let columns: Columns

	var body: some View {
		HStack(spacing: 8) {
			LineChip(row: row)

			VStack(alignment: .leading, spacing: 0) {
				HStack(spacing: 4) {
					TimeText(row: row, widest: columns.note)
					if let arrival = row.arrival { Text("→ \(Words.time(arrival))").font(.subheadline).monospacedDigit().lineLimit(1) }
				}

				Text(row.facts).font(.caption2).foregroundStyle(.secondary).lineLimit(1)
			}
			.frame(maxWidth: .infinity, alignment: .leading)

			Countdown(row: row, now: now)
		}
	}
}

private struct SmallRow: View {
	let row: BoardRow
	let now: Date?
	let columns: Columns

	var body: some View {
		VStack(alignment: .leading, spacing: 1) {
			HStack(spacing: 6) {
				LineChip(row: row)
				Spacer(minLength: 0)
				TimeText(row: row, widest: columns.note)
			}

			HStack(spacing: 4) {
				Text(row.arrival.map { "→ \(Words.time($0))" } ?? row.direction).font(.caption2).foregroundStyle(.secondary).lineLimit(1)
				Spacer(minLength: 0)
				Countdown(row: row, now: now, font: .caption2.weight(.semibold))
			}
		}
	}
}

/// "14:32 (+2)": the expected time, and behind it how far that is from the timetable; no note without live data.
private struct TimeText: View {
	let row: BoardRow
	/// The widest note of the rows around it: its room is kept.
	let widest: String

	@Environment(\.colorScheme) private var scheme

	var body: some View {
		HStack(alignment: .firstTextBaseline, spacing: 2) {
			Text(Words.time(row.time)).font(.subheadline.weight(.semibold)).monospacedDigit().strikethrough(row.isCancelled)

			if !widest.isEmpty {
				Text(widest).hidden()
					.overlay(alignment: .leading) {
						Text(row.note ?? "").foregroundStyle((row.delay ?? 0) > 0 ? Palette.late(scheme) : Palette.good(scheme)).fixedSize()
					}
					.font(.caption2)
					.monospacedDigit()
			}
		}
		.lineLimit(1)
		.fixedSize()
	}
}

private struct Countdown: View {
	let row: BoardRow
	let now: Date?
	var font = Font.caption.weight(.semibold)

	@Environment(\.colorScheme) private var scheme

	var body: some View {
		if row.isCancelled {
			Text(Words.text("Cancelled")).font(.caption2).foregroundStyle(Palette.late(scheme)).lineLimit(1).minimumScaleFactor(0.7)
		} else if let now, let text = row.countdown(now) {
			Text(text).font(font).monospacedDigit().lineLimit(1).minimumScaleFactor(0.8)
		}
	}
}

/// The line in its mode's colour, as in the app. Tinted and clear Home Screens keep only how opaque a colour is: a filled chip
/// would swallow its number there, so it is a faint one.
private struct LineChip: View {
	let row: BoardRow

	@Environment(\.widgetRenderingMode) private var rendering
	@ScaledMetric(relativeTo: .caption) var width: CGFloat = 36

	var body: some View {
		let isColoured = rendering == .fullColor

		Text(row.line.isEmpty ? "–" : row.line)
			.font(.caption.weight(.bold))
			.lineLimit(1)
			.minimumScaleFactor(0.7)
			.padding(.horizontal, 4)
			.frame(width: width, height: width * 0.55)
			.foregroundStyle(isColoured ? Color.white : Color.primary)
			.background(isColoured ? Palette.fill(row.mode) : Color.primary.opacity(0.2), in: RoundedRectangle(cornerRadius: 6, style: .continuous))
	}
}

/// The mode colours of Resources/Styles/Tokens.xaml, and the app's good and late in both appearances.
private enum Palette {
	static func fill(_ mode: BoardRow.Mode) -> Color {
		switch mode {
		case .tram: rgb(0xB3261E)
		case .bus: rgb(0x6B3FA0)
		case .suburban: rgb(0x1F7A4D)
		case .train: rgb(0x4B5B66)
		case .ferry: rgb(0x1D5FA8)
		case .cableCar: rgb(0x8A5A00)
		default: rgb(0x5B6B74)
		}
	}

	static func good(_ scheme: ColorScheme) -> Color { rgb(scheme == .dark ? 0x6FD19A : 0x1F7A4D) }
	static func late(_ scheme: ColorScheme) -> Color { rgb(scheme == .dark ? 0xFF9E80 : 0xB3401E) }

	private static func rgb(_ value: Int) -> Color {
		Color(red: Double(value >> 16 & 0xFF) / 255, green: Double(value >> 8 & 0xFF) / 255, blue: Double(value & 0xFF) / 255)
	}
}

// MARK: Lock Screen

private struct RectangularBoard: View {
	let entry: BoardEntry

	var body: some View {
		VStack(alignment: .leading, spacing: 1) {
			Text(entry.isOld ? "\(entry.age) · \(entry.title)" : entry.title).font(.caption.weight(.semibold)).lineLimit(1).widgetAccentable()

			if let note = entry.note {
				Text(note).font(.caption2).lineLimit(2)
			} else {
				ForEach(Array(entry.rows.prefix(2).enumerated()), id: \.offset) { _, row in
					HStack(spacing: 4) {
						Text(row.line).fontWeight(.bold)
						Text(row.arrival.map { "→ \(Words.time($0))" } ?? row.direction).lineLimit(1)
						Spacer(minLength: 2)
						Text(Words.time(row.time)).monospacedDigit().strikethrough(row.isCancelled).fixedSize()
							.accessibilityLabel(row.isCancelled ? "\(Words.time(row.time)), \(Words.text("Cancelled"))" : Words.time(row.time))
					}
					.font(.caption)
					.accessibilityElement(children: .combine)
				}
			}
		}
		.frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .leading)
	}
}

/// One line beside the date: only a single text is drawn there.
private struct InlineBoard: View {
	let entry: BoardEntry

	var body: some View {
		if let row = entry.running {
			Text("\(row.line) \(entry.clock(row)) → \(row.arrival.map(Words.time) ?? row.direction)")
		} else {
			Text(entry.title)
		}
	}
}

private struct CircularBoard: View {
	let entry: BoardEntry

	var body: some View {
		ZStack {
			AccessoryWidgetBackground()

			if let row = entry.running {
				VStack(spacing: 0) {
					Text(row.line).font(.headline).minimumScaleFactor(0.6).widgetAccentable()
					Text(entry.clock(row)).font(.caption2).monospacedDigit().minimumScaleFactor(0.7)
				}
				.lineLimit(1)
				.padding(4)
				.accessibilityElement(children: .combine)
			} else {
				Image(systemName: "tram.fill").accessibilityLabel(entry.title)
			}
		}
	}
}

private extension BoardEntry {
	/// The times or the position are not of now.
	var isOld: Bool { isStale || located != nil || isRough }

	/// Of when the times are, or what is wrong with the position.
	var age: String {
		if !isStale, isRough { return Words.text("Approximate location") }
		if !isStale, let located { return Words.text("Location %@", Words.time(located)) }
		return asOf.map { Words.text("As of %@", Words.time($0)) } ?? ""
	}

	/// Where there is room for the time only, "~" says that it is an old one.
	func clock(_ row: BoardRow) -> String { "\(isStale ? "~" : "")\(Words.time(row.time))" }

	/// The next one that really leaves: there is room for one only.
	var running: BoardRow? { rows.first { !$0.isCancelled } }
}

private extension BoardRow {
	/// "(+2)", "(+0)" on time, "(−1)" early; nil without live data.
	var note: String? {
		guard !isCancelled, let delay else { return nil }
		return delay < 0 ? "(−\(-delay))" : "(+\(delay))"
	}

	/// "4 min"; nothing from an hour on, where the clock time says it better.
	func countdown(_ now: Date) -> String? {
		let left = Int((time.timeIntervalSince(now) / 60).rounded(.down))
		return left < 1 ? Words.text("now") : left < 60 ? "\(left) min" : nil
	}

	/// The second line of a journey (WidgetSnapshots.JourneyFacts): "Walk 5 min · Pl. 4 · 47 min · changes: 6 › 8".
	var facts: String {
		var facts: [String] = []

		if walk > 0 { facts.append(Words.text("Walk %@", Words.duration(walk))) }
		if !platform.isEmpty { facts.append(platform) }
		if let arrival { facts.append(Words.duration(Int((arrival.timeIntervalSince(time) / 60).rounded()))) }

		facts.append(changes.isEmpty ? Words.text("Direct") : "\(Words.text(changes.count == 1 ? "change:" : "changes:")) \(changes.joined(separator: " › "))")

		return facts.joined(separator: " · ")
	}
}
