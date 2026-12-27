import XCTest

/// A walk through the installed app with a picture at every stop: the only look at the app there is without a Mac. It
/// checks nothing but that the app is still running at the end; the pictures are for the eye.
final class Tour: XCTestCase {
	private let app = XCUIApplication(bundleIdentifier: "dev.Scharkenberg.DDjourneys")

	override func setUp() {
		continueAfterFailure = true
	}

	func testTour() {
		// Defaults given at the start win over stored ones: German, the log on.
		app.launchArguments = ["-AppleLanguages", "(de)", "-AppleLocale", "de_DE", "-developerOptions", "True", "-logToFile", "True"]
		app.launch()
		picture("01-planner", after: 10)

		press(0.4, 0.17)
		picture("02-place-search", after: 3)
		app.typeText("Postplatz")
		picture("03-place-search-typed", after: 5)

		open("ddjourneys://plan?from=Hauptbahnhof&to=Hellerau&search=1", "04-results", after: 15)
		press(0.4, 0.35)
		picture("05-journey", after: 6)
		app.swipeUp()
		picture("06-journey-scrolled", after: 2)

		// The system's back swipe, caught half way and at its end.
		drag(from: 0.0, to: 0.9)
		picture("07-after-back-swipe", after: 2)

		open("ddjourneys://departures?at=Postplatz", "08-departures", after: 10)
		app.swipeUp()
		picture("09-departures-scrolled", after: 2)
		open("ddjourneys://map", "10-map", after: 20)
		open("ddjourneys://disruptions", "11-disruptions", after: 10)

		if app.tabBars.buttons.count == 4 {
			app.tabBars.buttons.element(boundBy: 3).tap()
			picture("12-more", after: 4)
			app.tabBars.buttons.element(boundBy: 0).tap()
			picture("13-planner-again", after: 3)
		}

		// The network map stands in the layers panel of the map, which is a web page.
		open("ddjourneys://map", "14-map-again", after: 10)

		let layers = app.webViews.buttons["Ebenen"].firstMatch

		if layers.waitForExistence(timeout: 5) {
			layers.tap()
			picture("15-map-layers", after: 2)

			let plan = app.webViews.descendants(matching: .any).matching(NSPredicate(format: "label == 'Liniennetzplan'")).firstMatch

			if plan.waitForExistence(timeout: 3) {
				plan.tap()
				picture("16-network-map", after: 25)
				app.pinch(withScale: 3, velocity: 2)
				picture("17-network-map-zoomed", after: 6)
			}
		}

		XCUIDevice.shared.orientation = .landscapeLeft
		open("ddjourneys://plan?from=Hauptbahnhof&to=Hellerau&search=1", "18-results-landscape", after: 15)
		press(0.2, 0.5)
		picture("19-journey-landscape", after: 8)
		XCUIDevice.shared.orientation = .portrait
		picture("20-portrait-again", after: 4)

		// What VoiceOver would read, and where everything stands.
		let tree = XCTAttachment(string: app.debugDescription)
		tree.name = "elements"
		tree.lifetime = .keepAlways
		add(tree)

		XCTAssertEqual(app.state, .runningForeground)
	}

	private func open(_ link: String, _ name: String, after seconds: TimeInterval) {
		app.open(URL(string: link)!)
		picture(name, after: seconds)
	}

	private func press(_ x: CGFloat, _ y: CGFloat) {
		app.coordinate(withNormalizedOffset: CGVector(dx: x, dy: y)).tap()
	}

	private func drag(from: CGFloat, to: CGFloat) {
		app.coordinate(withNormalizedOffset: CGVector(dx: from, dy: 0.5))
			.press(forDuration: 0.05, thenDragTo: app.coordinate(withNormalizedOffset: CGVector(dx: to, dy: 0.5)))
	}

	private func picture(_ name: String, after seconds: TimeInterval) {
		Thread.sleep(forTimeInterval: seconds)

		let shot = XCTAttachment(screenshot: XCUIScreen.main.screenshot())
		shot.name = name
		shot.lifetime = .keepAlways
		add(shot)
	}
}
