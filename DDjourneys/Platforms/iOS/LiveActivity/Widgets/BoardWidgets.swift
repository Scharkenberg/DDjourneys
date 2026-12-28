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
}

/// Loads a board and spreads it over time: a widget is a row of pictures made in advance, so it goes on by itself, without the
/// app and without the network, until iOS lets it load again (40 to 70 times a day for a widget one looks at often).
enum BoardTimeline {
	/// The most rows any size shows, with some to spare.
	static let most = 12
	private static let minutes = 40
	private static let interval: TimeInterval = 25 * 60

	static func make(_ key: String, _ entry: BoardEntry, none: String, load: () async throws -> [BoardRow]) async -> Timeline<BoardEntry> {
		let now = Date.now
		var board: Board

		do {
			board = Board(rows: try await load(), asOf: now)
			board.save(key)
		} catch {
			// Offline: the times known last, said to be old.
			board = Board.load(key) ?? Board(rows: [], asOf: now)
			board.isStale = true
		}

		func picture(_ date: Date, counts: Bool) -> BoardEntry {
			var picture = entry
			picture.date = date
			picture.rows = Array(board.upcoming(at: date).prefix(most))
			picture.asOf = board.asOf
			picture.isStale = board.isStale
			picture.counts = counts
			picture.note = picture.rows.isEmpty ? Words.text(board.isStale ? "Not updated" : none) : nil
			return picture
		}

		let minute = Date(timeIntervalSince1970: (now.timeIntervalSince1970 / 60).rounded(.down) * 60)
		let counted = minute.addingTimeInterval(TimeInterval(minutes * 60))

		var entries = [picture(now, counts: true)]
		entries += (1..<minutes).map { picture(minute.addingTimeInterval(TimeInterval($0 * 60)), counts: true) }

		// Later on only when a row is gone, in case iOS makes the widget wait.
		let gone = Set(board.rows.map { $0.time.addingTimeInterval(60) }.filter { $0 > counted })
		entries += ([counted] + gone.sorted()).map { picture($0, counts: false) }

		return Timeline(entries: entries, policy: .after(reload(board, now)))
	}

	private static func reload(_ board: Board, _ now: Date) -> Date {
		if board.isStale { return now.addingTimeInterval(10 * 60) }

		// Nothing for more than an hour (at night): not before it gets interesting.
		guard let next = board.upcoming(at: now).first?.time else { return now.addingTimeInterval(60 * 60) }

		return max(now.addingTimeInterval(interval), min(next.addingTimeInterval(-45 * 60), now.addingTimeInterval(3 * 3600)))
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

/// Links of the app's external contract (docs/EXTERNAL_CONTRACT.md).
private enum Links {
	static func make(_ command: String, _ items: [URLQueryItem]) -> URL? {
		var parts = URLComponents()
		parts.scheme = "ddjourneys"
		parts.host = command
		parts.queryItems = items
		return parts.url
	}

	/// The name stands beside the stop: with another provider chosen in the app the name is looked up.
	static func place(_ key: String, _ place: BoardService.Place) -> [URLQueryItem] {
		if Int(place.id) == nil { return [URLQueryItem(name: key, value: "\(place.city) \(place.name)")] }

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

	var body: some View {
		VStack(alignment: .leading, spacing: 4) {
			HStack(spacing: 6) {
				Text(entry.title).font(.footnote.weight(.semibold)).lineLimit(1).widgetAccentable()
				Spacer(minLength: 0)

				if let asOf = entry.asOf {
					if !isSmall || entry.isStale {
						Text(entry.isStale ? Words.text("As of %@", Words.time(asOf)) : Words.time(asOf))
							.font(.caption2)
							.foregroundStyle(entry.isStale ? AnyShapeStyle(.orange) : AnyShapeStyle(.secondary))
							.lineLimit(1)
							.layoutPriority(1)
							.accessibilityLabel(Words.text("Updated %@", Words.time(asOf)))
					}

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
			let shown = Array(entry.rows.prefix(fitting).enumerated())

			VStack(spacing: 0) {
				ForEach(shown, id: \.offset) { _, row in
					Group {
						if isSmall {
							SmallRow(row: row, now: entry.counts ? entry.date : nil)
						} else if row.arrival != nil {
							JourneyRow(row: row, now: entry.counts ? entry.date : nil)
						} else {
							DepartureRow(row: row, now: entry.counts ? entry.date : nil)
						}
					}
					.frame(height: space.size.height / CGFloat(fitting))
					.accessibilityElement(children: .combine)
				}
			}
			.frame(maxHeight: .infinity, alignment: .top)
		}
		.invalidatableContent()
	}
}

private struct DepartureRow: View {
	let row: BoardRow
	let now: Date?

	var body: some View {
		HStack(spacing: 8) {
			LineChip(row: row)

			// The platform only where the destination leaves room for it.
			ViewThatFits(in: .horizontal) {
				HStack(spacing: 8) {
					Text(row.direction).font(.subheadline)
					Spacer(minLength: 0)
					Text(row.platform).font(.caption2).foregroundStyle(.secondary)
				}

				Text(row.direction).font(.subheadline)
			}
			.lineLimit(1)
			.frame(maxWidth: .infinity, alignment: .leading)

			TimeText(row: row).layoutPriority(1)
			Countdown(row: row, now: now).frame(width: 44, alignment: .trailing)
		}
	}
}

private struct JourneyRow: View {
	let row: BoardRow
	let now: Date?

	var body: some View {
		HStack(spacing: 8) {
			LineChip(row: row)

			VStack(alignment: .leading, spacing: 0) {
				HStack(spacing: 4) {
					TimeText(row: row)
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

	var body: some View {
		VStack(alignment: .leading, spacing: 1) {
			HStack(spacing: 6) {
				LineChip(row: row)
				Spacer(minLength: 0)
				TimeText(row: row)
			}

			HStack(spacing: 4) {
				Text(row.arrival.map { "→ \(Words.time($0))" } ?? row.direction).font(.caption2).foregroundStyle(.secondary).lineLimit(1)
				Spacer(minLength: 0)
				Countdown(row: row, now: now, font: .caption2.weight(.semibold))
			}
		}
	}
}

/// "14:32 (+2)": the expected time, and behind it how far that is from the timetable.
private struct TimeText: View {
	let row: BoardRow

	@Environment(\.colorScheme) private var scheme

	var body: some View {
		HStack(alignment: .firstTextBaseline, spacing: 2) {
			Text(Words.time(row.time)).font(.subheadline.weight(.semibold)).monospacedDigit().strikethrough(row.isCancelled)

			if !row.isCancelled, let delay = row.delay, delay != 0 {
				Text(delay > 0 ? "(+\(delay))" : "(−\(-delay))").font(.caption2).monospacedDigit()
					.foregroundStyle(delay > 0 ? Palette.late(scheme) : Palette.good(scheme))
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
			Text(entry.title).font(.caption.weight(.semibold)).lineLimit(1).widgetAccentable()

			if let note = entry.note {
				Text(note).font(.caption2).lineLimit(2)
			} else {
				ForEach(Array(entry.rows.prefix(2).enumerated()), id: \.offset) { _, row in
					HStack(spacing: 4) {
						Text(row.line).fontWeight(.bold)
						Text(row.arrival.map { "→ \(Words.time($0))" } ?? row.direction).lineLimit(1)
						Spacer(minLength: 2)
						Text(Words.time(row.time)).monospacedDigit().strikethrough(row.isCancelled).fixedSize()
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
			Text("\(row.line) \(Words.time(row.time)) → \(row.arrival.map(Words.time) ?? row.direction)")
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
					Text(Words.time(row.time)).font(.caption2).monospacedDigit().minimumScaleFactor(0.7)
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
	/// The next one that really leaves: there is room for one only.
	var running: BoardRow? { rows.first { !$0.isCancelled } }
}

private extension BoardRow {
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
