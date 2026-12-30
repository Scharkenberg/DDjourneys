using DDjourneys.Core.Api;
using DDjourneys.Core.Models;
using DDjourneys.Core.Providers.Parking;
using DDjourneys.Core.Providers.Trias;
using DDjourneys.Core.Providers.Vvo;
using DDjourneys.Core.Providers.Vvo.Mapping;
using DDjourneys.Core.Providers.Vvo.Models;
using DDjourneys.Core.Providers.Vvo.Parsing;
using DDjourneys.Core.Providers.Vvo.Serialization;
using DDjourneys.Core.Services;
using System.Net;
using System.Text.Json;
using System.Text;
using System.Xml.Linq;
using Xunit;
using Location = DDjourneys.Core.Models.Location;

namespace DDjourneys.Tracking.Tests;

/// <summary>TRIAS version fallback (1.4 to 1.1), request element order and the new response readers.</summary>
public sealed class TriasVersioningTests
{
	private const string Rejected =
		"<Trias><ServiceDelivery><DeliveryPayload><TripResponse>"
		+ "<ErrorMessage><Code>UNKNOWN_ELEMENT</Code><Text><Text>not understood</Text></Text></ErrorMessage>"
		+ "</TripResponse></DeliveryPayload></ServiceDelivery></Trias>";

	private const string Accepted =
		"<Trias><ServiceDelivery><DeliveryPayload><TripResponse>"
		+ "<TripResult><ResultId>1</ResultId></TripResult>"
		+ "</TripResponse></DeliveryPayload></ServiceDelivery></Trias>";

	private static string VersionOf(string body) => XDocument.Parse(body).Root!.Attribute("version")!.Value;

	private static TriasClient ClientAccepting(string acceptedVersion, List<string> seen) =>
		new(
			new ApiClient(
				new HttpClient(
					new StubHandler(
						(request, body) =>
						{
							string version = VersionOf(body);

							seen.Add(version);

							return Respond(version == acceptedVersion ? Accepted : Rejected);
						}))));

	private static HttpResponseMessage Respond(string xml) =>
		new(HttpStatusCode.OK) { Content = new StringContent(xml, Encoding.UTF8, "text/xml") };

	private static Location Stop(string id, string name) =>
		new() { Id = id, Name = name, Kind = PlaceKind.Stop };

	private static XDocument Trip(TriasDialect dialect, MaxTransfers transfers = MaxTransfers.Two) =>
		TriasRequests.Trip(
			new JourneyQuery
			{
				From = Stop("de:14612:28", "Hauptbahnhof"),
				To = Stop("de:14612:5", "Postplatz"),
				DateTime = new DateTimeOffset(2026, 10, 5, 8, 0, 0, TimeSpan.Zero),
				Routing = new RoutingPreferences { MaxTransfers = transfers }
			},
			dialect);

	[Theory]
	[InlineData(1, null)]
	[InlineData(90, "PT90M")]
	public void One_stopover_is_asked_with_its_stay(int minutes, string? expected)
	{
		XDocument request = TriasRequests.Trip(
			new JourneyQuery
			{
				From = Stop("de:14612:28", "Hauptbahnhof"),
				To = Stop("de:14612:5", "Postplatz"),
				Stopovers = [new(Stop("de:14612:13", "Albertplatz"), minutes)]
			},
			TriasDialect.Latest);

		XElement via = Assert.Single(request.Descendants(), element => element.Name.LocalName == "Via");

		Assert.Equal(expected, via.Elements().SingleOrDefault(element => element.Name.LocalName == "DwellTime")?.Value);
	}

	[Fact]
	public void A_trip_that_is_only_a_walk_is_a_journey()
	{
		XDocument answer = XDocument.Parse(
			"<Trias><TripResponse><TripResult><Trip><TripId>1</TripId><Duration>PT4M</Duration><StartTime>2026-10-05T08:00:00Z</StartTime>"
			+ "<TripLeg><ContinuousLeg><Duration>PT4M</Duration></ContinuousLeg></TripLeg></Trip></TripResult></TripResponse></Trias>");

		JourneyLeg walk = Assert.Single(Assert.Single(TriasMapper.MapJourneys(answer, Stop("de:14612:28", "A"), Stop("de:14612:5", "B"))).Legs);

		Assert.Equal((TransitMode.Walk, "A", "B", TimeSpan.FromMinutes(4)), (walk.Mode, walk.From.Name, walk.To.Name, walk.ScheduledArrival - walk.ScheduledDeparture));
	}

	[Fact]
	public async Task A_rejected_request_steps_down_one_version_at_a_time()
	{
		List<string> seen = [];
		TriasClient client = ClientAccepting("1.2", seen);

		XDocument response =
			await client.SendAsync(TriasRequestKind.Trip, dialect => Trip(dialect), CancellationToken.None);

		Assert.Equal(["1.4", "1.3", "1.2"], seen);
		Assert.Contains(response.Descendants(), element => element.Name.LocalName == "TripResult");
	}

	[Fact]
	public async Task The_working_version_is_remembered_per_kind_of_request()
	{
		List<string> seen = [];
		TriasClient client = ClientAccepting("1.3", seen);

		await client.SendAsync(TriasRequestKind.Trip, dialect => Trip(dialect), CancellationToken.None);
		seen.Clear();
		await client.SendAsync(TriasRequestKind.Trip, dialect => Trip(dialect), CancellationToken.None);

		Assert.Equal(["1.3"], seen);
		Assert.Equal(3, client.Current(TriasRequestKind.Trip).Minor);
		Assert.Equal(4, client.Current(TriasRequestKind.StopEvent).Minor);
	}

	[Fact]
	public async Task An_empty_board_does_not_change_the_working_version()
	{
		bool empty = false;

		// The VVO's server: 1.2 calls an empty board an internal error, 1.1 names it.
		TriasClient client = new(new ApiClient(new HttpClient(new StubHandler((request, body) => Respond(VersionOf(body) switch
		{
			"1.2" => empty ? Rejected.Replace("UNKNOWN_ELEMENT", "-100") : Accepted,
			"1.1" => Rejected.Replace("UNKNOWN_ELEMENT", "-4030"),
			_ => Rejected
		})))));

		await client.SendAsync(TriasRequestKind.StopEvent, dialect => Trip(dialect), CancellationToken.None);
		empty = true;

		XDocument answer = await client.SendAsync(TriasRequestKind.StopEvent, dialect => Trip(dialect), CancellationToken.None);

		Assert.True(TriasMapper.IsNoResult(TriasMapper.Error(answer)?.Code));
		Assert.Equal(2, client.Current(TriasRequestKind.StopEvent).Minor);
	}

	[Fact]
	public async Task A_no_result_answer_is_not_a_rejection()
	{
		List<string> seen = [];

		var client =
			new TriasClient(
				new ApiClient(
					new HttpClient(
						new StubHandler(
							(request, body) =>
							{
								seen.Add(VersionOf(body));

								return Respond(Rejected.Replace("UNKNOWN_ELEMENT", "TRIP_NOTRIPFOUND"));
							}))));

		await client.SendAsync(TriasRequestKind.Trip, dialect => Trip(dialect), CancellationToken.None);

		Assert.Equal(["1.4"], seen);
	}

	[Fact]
	public async Task When_every_version_is_rejected_the_last_error_answer_is_returned()
	{
		List<string> seen = [];
		TriasClient client = ClientAccepting("none", seen);

		XDocument response =
			await client.SendAsync(TriasRequestKind.Trip, dialect => Trip(dialect), CancellationToken.None);

		Assert.Equal(["1.4", "1.3", "1.2", "1.1"], seen);
		Assert.Equal("UNKNOWN_ELEMENT", TriasMapper.Error(response)?.Code);
	}

	[Fact]
	public void Trip_parameters_follow_the_schema_sequence()
	{
		XElement parameters =
			Trip(TriasDialect.Latest).Descendants().First(element => element.Name.LocalName == "Params");

		string[] names = [.. parameters.Elements().Select(element => element.Name.LocalName)];

		Assert.DoesNotContain("TransferLimit", names);

		string[] ordered =
			["WalkSpeed", "NumberOfResults", "InterchangeLimit", "AlgorithmType", "IncludeTrackSections", "IncludeSituationInfo", "IncludeIntermediateStops", "IncludeFares"];

		int[] positions = [.. ordered.Select(name => Array.IndexOf(names, name))];

		Assert.DoesNotContain(-1, positions);
		Assert.Equal(positions.Order(), positions);
	}

	[Fact]
	public void Older_versions_drop_the_newer_content_flags()
	{
		string[] names =
			[.. Trip(new TriasDialect(2)).Descendants().First(element => element.Name.LocalName == "Params")
				.Elements().Select(element => element.Name.LocalName)];

		Assert.DoesNotContain("IncludeSituationInfo", names);
		Assert.DoesNotContain("IncludeEstimatedTimes", names);
		Assert.Contains("IncludeFares", names);
	}

	[Fact]
	public void The_envelope_carries_the_dialect_version()
	{
		Assert.Equal("1.3", VersionOf(Trip(new TriasDialect(3)).ToString()));
	}

	[Fact]
	public void No_transfers_is_not_sent_as_a_limit()
	{
		bool hasLimit =
			Trip(TriasDialect.Latest, MaxTransfers.None).Descendants()
				.Any(element => element.Name.LocalName == "InterchangeLimit");

		Assert.False(hasLimit);
	}

	[Fact]
	public void Trip_info_asks_for_calls_estimates_and_position()
	{
		XDocument request = TriasRequests.TripInfo("ref:1", "2026-10-05", TriasDialect.Latest);

		string[] names =
			[.. request.Descendants().First(element => element.Name.LocalName == "Params").Elements()
				.Select(element => element.Name.LocalName)];

		Assert.Equal(
			["IncludeCalls", "IncludeEstimatedTimes", "IncludePosition", "IncludeService", "IncludeSituationInfo"],
			names);
	}

	[Fact]
	public void Trip_info_calls_become_a_run_with_the_current_stop_marked()
	{
		XDocument response =
			XDocument.Parse(
				"<Trias><TripInfoResult>"
				+ "<PreviousCall><CallAtStop><StopPointRef>de:14612:1:1</StopPointRef><StopPointName><Text>A</Text></StopPointName></CallAtStop></PreviousCall>"
				+ "<CurrentPosition><GeoPosition><Longitude>13.7</Longitude><Latitude>51.0</Latitude></GeoPosition></CurrentPosition>"
				+ "<OnwardCall><CallAtStop><StopPointRef>de:14612:2:1</StopPointRef><StopPointName><Text>B</Text></StopPointName></CallAtStop></OnwardCall>"
				+ "<OnwardCall><CallAtStop><StopPointRef>de:14612:3:1</StopPointRef><StopPointName><Text>C</Text></StopPointName></CallAtStop></OnwardCall>"
				+ "</TripInfoResult></Trias>");

		RunDetail run = TriasMapper.MapRun(response, "de:14612:2");

		Assert.Equal([RunPosition.Previous, RunPosition.Current, RunPosition.Onward],
			run.Stops.Select(stop => stop.Position));
		Assert.Equal(51.0, run.Vehicle?.Latitude);
		Assert.Equal(13.7, run.Vehicle?.Longitude);
	}

	[Fact]
	public void Referenced_situations_become_leg_and_journey_notices()
	{
		XDocument response =
			XDocument.Parse(
				"<Trias><TripResponse>" + "<TripResponseContext><Situations><PtSituation>"
				+ "<SituationNumber>S1</SituationNumber><Summary>Line 3 diverted</Summary><Description>Because of works</Description>"
				+ "</PtSituation></Situations></TripResponseContext>"
				+ "<TripResult><ResultId>r</ResultId><Trip><TripId>t</TripId>"
				+ "<TripLeg><LegId>1</LegId><TimedLeg><Service><SituationFullRef><SituationNumber>S1</SituationNumber></SituationFullRef></Service></TimedLeg></TripLeg>"
				+ "<SituationFullRef><SituationNumber>S1</SituationNumber></SituationFullRef>"
				+ "</Trip></TripResult>" + "</TripResponse></Trias>");

		Journey journey =
			Assert.Single(
				TriasMapper.MapJourneys(response, Stop("de:14612:28", "A"), Stop("de:14612:5", "B")));

		Assert.Contains("Line 3 diverted", journey.Notices);
		Assert.Contains("Line 3 diverted", journey.Legs[0].Notices);
	}

	private sealed class StubHandler(Func<HttpRequestMessage, string, HttpResponseMessage> respond) : HttpMessageHandler
	{
		protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
			CancellationToken cancellationToken)
		{
			string body =
				request.Content is null
					? string.Empty
					: await request.Content.ReadAsStringAsync(cancellationToken);

			return respond(request, body);
		}
	}
}

/// <summary>The cleaning of provider notices: markup goes, the text stays - also where the text itself has angle brackets.</summary>
public sealed class VvoNoticeParserTests
{
	[Fact]
	public void Tags_are_removed_and_their_text_stays()
	{
		string text = VvoNoticeParser.Parse("<p>Umleitung <b>Linie 11</b></p>");

		Assert.Contains("Umleitung", text, StringComparison.Ordinal);
		Assert.Contains("Linie 11", text, StringComparison.Ordinal);
		Assert.DoesNotContain("<", text, StringComparison.Ordinal);
	}

	[Fact]
	public void A_comparison_sign_is_text_not_a_tag()
	{
		string text = VvoNoticeParser.Parse("<p>Wartezeit < 10 min<br>Ersatzbus ab Postplatz</p>");

		Assert.Contains("Wartezeit < 10 min", text, StringComparison.Ordinal);
		Assert.Contains("Ersatzbus ab Postplatz", text, StringComparison.Ordinal);
		Assert.DoesNotContain("<br", text, StringComparison.Ordinal);
		Assert.DoesNotContain("</p", text, StringComparison.Ordinal);
	}

	[Fact]
	public void An_unfinished_tag_does_not_let_later_markup_through()
	{
		string text = VvoNoticeParser.Parse("<p>Halt entfällt <a href=\"x>weiter</p><p>Zweiter <b>Absatz</b></p>");

		Assert.Contains("Halt entfällt", text, StringComparison.Ordinal);
		Assert.DoesNotContain("<b>", text, StringComparison.Ordinal);
	}
}

/// <summary>
/// Answers the fault-injection pass found to break the parsers (2026-12-25): a JSON null where a point string normally
/// stands threw a NullReferenceException instead of being skipped.
/// </summary>
public sealed class VvoPartialAnswerTests
{
	[Fact]
	public void NullPointEntriesDoNotThrow()
	{
		var response = JsonSerializer.Deserialize(
			"""{"Points":[null,"33000037||Dresden|Postplatz|5657516|4621304|0||"],"Status":{"Code":"Ok"}}""",
			VvoJsonContext.Default.VvoPointResponse);

		Assert.NotNull(response);
		Assert.Equal(2, response.Points.Count);
		Assert.Equal("Postplatz", response.Points[1].Name);
		Assert.Equal(string.Empty, response.Points[0].Id);
	}

	[Theory]
	[InlineData("DD Laubegast Kronstädter Platz", "Dresden Laubegast Kronstädter Platz", "Dresden")]
	[InlineData("Weinböhla (Rathausstraße)", "Weinböhla (Rathausstraße)", null)]
	public void A_run_stop_says_Dresden_not_DD(string sent, string name, string? place)
	{
		RunStop stop = Assert.Single(VvoNetworkMapper.MapRun(new VvoRunResponse { Stops = [new() { Name = sent, Place = "" }] }));

		Assert.Equal((name, place), (stop.Station.Name, stop.Station.Place));
	}

	[Theory]
	[InlineData("33000001|||Name|5657516|4621304|0||", "Dresden")]
	[InlineData("33000001||Radebeul|Name|5657516|4621304|0||", "Radebeul")]
	public void A_map_pin_is_named_by_its_stop_not_its_town(string pin, string place)
	{
		Location? stop = VvoNetworkProvider.PinToStop(pin);

		Assert.Equal("Name", stop?.Name);
		Assert.Equal(place, stop?.Place);
	}

	[Fact]
	public void A_car_park_without_a_count_is_counted_by_its_sensors()
	{
		ParkingSite? site = VvoParkingProvider.MapSite(
			new VvoParkingSite
			{
				Id = "1",
				Latitude = 51,
				Longitude = 13,
				Total = 3,
				FreeNow = -1,
				LiveData = [new() { Status = 0 }, new() { Status = 1 }, new() { Status = -1 }]
			});

		Assert.Equal((3, 1), (site?.Total, site?.Free));
	}
}

public class VvoStopStatesTests
{
	/// <summary>A point near Moritzburg from which the VVO found ways (2026-12-29); links carry such points without an id.</summary>
	[Fact]
	public void A_free_point_gets_an_id_the_router_takes()
	{
		Location point = new VvoLocationProvider(null!).PointAt(51.1762, 13.7089, "Treff 12:30");

		Assert.Matches("^coord:46196\\d\\d:4873\\d\\d:NAV4:Treff 12 30$", point.Id);
		Assert.True(point.IsRoutable);
	}

	/// <summary>The VVO said 11 minutes for the 737 metres on the road and left out the 234 before them (2026-12-29).</summary>
	[Theory]
	[InlineData(PlaceKind.Coordinate, WalkingPace.Normal, 15)]
	[InlineData(PlaceKind.Address, WalkingPace.Slow, 16)]
	[InlineData(PlaceKind.Stop, WalkingPace.Normal, 11)]
	public void The_way_from_a_place_to_the_road_is_counted(PlaceKind kind, WalkingPace pace, int minutes)
	{
		var response = new VvoTripResponse
		{
			Routes =
			[
				new VvoRoute
				{
					Duration = 21,
					MapData = ["Footpath|5651500|4640000|5651734|4640000|5652471|4640000|"],
					PartialRoutes =
					[
						new VvoPartialRoute { Mot = new VvoMot { Type = "Footpath" }, Duration = 11, MapDataIndex = 0 },
						new VvoPartialRoute
						{
							Mot = new VvoMot { Type = "Tram", Name = "3" },
							Duration = 10,
							RegularStops = [new VvoStop { DataId = "1", Name = "A" }, new VvoStop { DataId = "2", Name = "B" }]
						}
					]
				}
			]
		};

		Journey journey = Assert.Single(VvoJourneyMapper.Map(response, new Location { Id = "x", Name = "Start", Kind = kind }, pace: pace));

		Assert.Equal(TimeSpan.FromMinutes(minutes), journey.AccessDuration);
		Assert.Equal(TimeSpan.FromMinutes(minutes + 10), journey.PlannedDuration);
	}

	[Theory]
	[InlineData("Cancelled", true)]
	[InlineData("cancelled", true)]
	[InlineData(" CANCELLED ", true)]
	[InlineData("Delayed", false)]
	[InlineData("", false)]
	[InlineData(null, false)]
	public void IsCancelled_matches_the_provider_state(string? state, bool expected)
	{
		Assert.Equal(expected, VvoStopStates.IsCancelled(state));
	}
}

/// <summary>Ticket choice by passenger, operating days, and their TRIAS request and response sides.</summary>
public sealed class FaresAndOperatingDaysTests
{
	private static JourneyFare Fare(string name, decimal price, FareKind kind, params PassengerCategory[] passengers) =>
		new() { Name = name, Price = price, Kind = kind, Passengers = passengers };

	[Fact]
	public void The_ticket_for_the_chosen_passenger_wins()
	{
		JourneyFare[] fares =
		[
			Fare("Day", 6.00m, FareKind.Day, PassengerCategory.Adult),
			Fare("Single child", 1.60m, FareKind.Single, PassengerCategory.Child),
			Fare("Single adult", 2.70m, FareKind.Single, PassengerCategory.Adult)];

		Assert.Equal("Single adult", FareChoice.Preferred(fares, PassengerCategory.Adult)?.Name);
		Assert.Equal("Single child", FareChoice.Preferred(fares, PassengerCategory.Child)?.Name);
	}

	[Fact]
	public void A_passenger_without_a_ticket_gets_the_adult_one()
	{
		JourneyFare[] fares =
		[
			Fare("Single child", 1.60m, FareKind.Single, PassengerCategory.Child),
			Fare("Single adult", 2.70m, FareKind.Single, PassengerCategory.Adult)];

		Assert.Equal("Single adult", FareChoice.Preferred(fares, PassengerCategory.Senior)?.Name);
	}

	[Fact]
	public void Tickets_without_a_passenger_statement_count_as_the_normal_price()
	{
		JourneyFare[] fares =
		[
			Fare("Day", 6.00m, FareKind.Day),
			Fare("Single", 2.70m, FareKind.Single)];

		Assert.Equal("Single", FareChoice.Preferred(fares, PassengerCategory.Adult)?.Name);
		Assert.Equal("Single", FareChoice.Preferred(fares, PassengerCategory.Child)?.Name);
	}

	[Fact]
	public void Nothing_is_chosen_without_a_price()
	{
		Assert.Null(FareChoice.Preferred([new JourneyFare { Name = "Info" }], PassengerCategory.Adult));
		Assert.Null(FareChoice.Preferred([], PassengerCategory.Adult));
	}

	[Fact]
	public void The_pattern_gives_the_weekdays_and_the_day_lookup()
	{
		var days =
			new OperatingDays
			{
				From = new DateOnly(2026, 10, 5),
				To = new DateOnly(2026, 10, 11),
				Pattern = "1111100"
			};

		Assert.Equal(
			[DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday],
			days.Weekdays);

		Assert.True(days.RunsOn(new DateOnly(2026, 10, 9)));
		Assert.False(days.RunsOn(new DateOnly(2026, 10, 10)));
		Assert.Null(days.RunsOn(new DateOnly(2026, 10, 12)));
	}

	[Fact]
	public void The_weekdays_are_listed_Monday_first_whatever_day_the_pattern_starts_on()
	{
		var days = new OperatingDays { From = new DateOnly(2026, 10, 4), Pattern = "1000001" };

		// 2026-10-04 is a Sunday: the first and the last character are Sunday and Saturday.
		Assert.Equal([DayOfWeek.Saturday, DayOfWeek.Sunday], days.Weekdays);
	}

	private static XDocument Trip(TriasDialect dialect, PassengerCategory passenger) =>
		TriasRequests.Trip(
			new JourneyQuery
			{
				From = new Location { Id = "de:14612:28", Name = "A", Kind = PlaceKind.Stop },
				To = new Location { Id = "de:14612:5", Name = "B", Kind = PlaceKind.Stop },
				DateTime = new DateTimeOffset(2026, 10, 5, 8, 0, 0, TimeSpan.Zero),
				Routing = new RoutingPreferences { Passenger = passenger }
			},
			dialect);

	private static string[] ParamNames(XDocument request) =>
		[.. request.Descendants().First(element => element.Name.LocalName == "Params").Elements()
			.Select(element => element.Name.LocalName)];

	[Fact]
	public void A_non_adult_passenger_is_sent_as_the_last_parameter()
	{
		XDocument request = Trip(TriasDialect.Latest, PassengerCategory.Child);
		string[] names = ParamNames(request);

		Assert.Equal("FaresParam", names[^1]);
		Assert.Equal("IncludeOperatingDays", names[^2]);

		Assert.Equal("Child",
			request.Descendants().First(element => element.Name.LocalName == "PassengerCategory").Value);
	}

	[Fact]
	public void The_adult_is_the_default_and_not_sent()
	{
		Assert.DoesNotContain("FaresParam", ParamNames(Trip(TriasDialect.Latest, PassengerCategory.Adult)));
	}

	[Fact]
	public void Older_versions_ask_for_neither_operating_days_nor_a_passenger()
	{
		string[] v12 = ParamNames(Trip(new TriasDialect(2), PassengerCategory.Child));
		string[] v13 = ParamNames(Trip(new TriasDialect(3), PassengerCategory.Child));

		Assert.DoesNotContain("IncludeOperatingDays", v12);
		Assert.DoesNotContain("FaresParam", v12);
		Assert.Contains("IncludeOperatingDays", v13);
		Assert.DoesNotContain("FaresParam", v13);
	}

	[Fact]
	public void Operating_days_and_ticket_passengers_are_read_from_a_trip()
	{
		XDocument response =
			XDocument.Parse(
				"<Trias><TripResponse><TripResult><ResultId>r</ResultId><Trip><TripId>t</TripId>"
				+ "<TripLeg><LegId>1</LegId><TimedLeg>" + "<Service/>"
				+ "<OperatingDays><From>2026-10-05</From><To>2026-10-11</To><Pattern>1111100</Pattern></OperatingDays>"
				+ "</TimedLeg></TripLeg></Trip>"
				+ "<TripFares><Ticket><TicketName>Single</TicketName><Price>1.60</Price><ValidFor>Child</ValidFor></Ticket>"
				+ "<Ticket><TicketName>Single</TicketName><Price>2.70</Price><ValidFor>Adult</ValidFor></Ticket></TripFares>"
				+ "</TripResult></TripResponse></Trias>");

		Journey journey =
			Assert.Single(
				TriasMapper.MapJourneys(response, new Location { Id = "de:14612:28", Name = "A" },
					new Location { Id = "de:14612:5", Name = "B" }));

		Assert.Equal(5, journey.Legs[0].OperatingDays?.Weekdays.Count);
		Assert.Equal([PassengerCategory.Child], journey.Fares[0].Passengers);
		Assert.Equal(2.70m, FareChoice.Preferred(journey.Fares, PassengerCategory.Adult)?.Price);
	}
}

/// <summary>
/// The advice behind the ticket card of a journey: the zone count, the single-versus-day break-even,
/// the Deutschlandticket coverage and its amortization - numbers only,
/// the app words them in one place.
/// </summary>
public sealed class TicketAdvisorTests
{
	private static JourneyFare Fare(decimal price, FareKind kind = FareKind.Single, string? zones = null,
		string? description = null, params PassengerCategory[] passengers) =>
		new()
		{
			Name = "Fare",
			Price = price,
			Kind = kind,
			Zones = zones,
			Description = description,
			Passengers = passengers
		};

	private static JourneyLeg Leg(TransitMode mode) =>
		new()
		{
			Mode = mode,
			From = new Station { Id = "a", Name = "Origin" },
			To = new Station { Id = "z", Name = "Destination" }
		};

	private static Journey JourneyOf(params TransitMode[] modes) =>
		new()
		{
			Legs = [.. modes.Select(Leg)],
			From = new Station { Id = "a", Name = "Origin" },
			To = new Station { Id = "z", Name = "Destination" }
		};

	[Fact]
	public void The_day_ticket_wins_from_the_ride_that_makes_it_cheaper()
	{
		TicketAdvice advice =
			TicketAdvisor.Advise(
				JourneyOf(TransitMode.Tram),
				[
					Fare(3.10m, zones: "Dresden, Radebeul"),
					Fare(6.80m, FareKind.Day)],
				PassengerCategory.Adult);

		// Two singles (6,20 €) are still cheaper than the day ticket (6,80 €); three are not.
		Assert.Equal(3, advice.DayWinsFromRide);

		// A day ticket at exactly the price of two singles still needs the third ride to win.
		Assert.Equal(
			3,
			TicketAdvisor.Advise(JourneyOf(TransitMode.Tram), [Fare(3.40m), Fare(6.80m, FareKind.Day)],
				PassengerCategory.Adult).DayWinsFromRide);

		// A day ticket cheaper than a single wins from the first ride.
		Assert.Equal(
			1,
			TicketAdvisor.Advise(JourneyOf(TransitMode.Tram), [Fare(7.00m), Fare(6.80m, FareKind.Day)],
				PassengerCategory.Adult).DayWinsFromRide);

		// Without both prices there is no comparison.
		Assert.Null(
			TicketAdvisor.Advise(JourneyOf(TransitMode.Tram), [Fare(3.10m)],
				PassengerCategory.Adult).DayWinsFromRide);
	}

	[Fact]
	public void The_deutschlandticket_pays_for_itself_after_its_price_in_single_rides()
	{
		// A journey without a time is priced by today's month; the rides follow from that price.
		TicketAdvice advice =
			TicketAdvisor.Advise(JourneyOf(TransitMode.Tram), [Fare(3.10m)], PassengerCategory.Adult);

		Assert.Equal((int)Math.Ceiling(advice.DeutschlandTicketPrice / 3.10m), advice.DeutschlandTicketRides);

		// 63 € at 3,10 € a ride: 20 rides (62 €) are not enough, 21 (65,10 €) are.
		Assert.Equal(21, (int)Math.Ceiling(TicketAdvisor.DeutschlandTicketPriceOn(new DateOnly(2026, 6, 1)) / 3.10m));
	}

	[Fact]
	public void The_deutschlandticket_price_is_the_one_of_the_journeys_month()
	{
		Assert.Equal(58m, TicketAdvisor.DeutschlandTicketPriceOn(new DateOnly(2025, 12, 31)));
		Assert.Equal(63m, TicketAdvisor.DeutschlandTicketPriceOn(new DateOnly(2026, 1, 1)));
		Assert.Equal(63m, TicketAdvisor.DeutschlandTicketPriceOn(new DateOnly(2026, 12, 31)));
		Assert.Equal(66.80m, TicketAdvisor.DeutschlandTicketPriceOn(new DateOnly(2027, 1, 1)));
		Assert.Equal(58m, TicketAdvisor.DeutschlandTicketPriceOn(new DateOnly(2024, 6, 1)));
	}

	[Fact]
	public void The_zones_come_from_the_fares_the_provider_quotes()
	{
		TicketAdvice advice = TicketAdvisor.Advise(JourneyOf(TransitMode.Tram),
			[Fare(3.10m, zones: "Dresden, Radebeul, Coswig")], PassengerCategory.Adult);

		Assert.Equal(3, advice.ZoneCount);
		Assert.Equal(TicketCoverage.WithinVerbund, advice.Coverage);

		// The provider's own count as words, when it names no zones.
		Assert.Equal(
			1,
			TicketAdvisor.Advise(JourneyOf(TransitMode.Tram), [Fare(3.10m, description: "1 Tarifzone")],
				PassengerCategory.Adult).ZoneCount);

		// A tariff level or a validity is not a zone count.
		Assert.Null(
			TicketAdvisor.Advise(JourneyOf(TransitMode.Tram),
				[Fare(3.10m, description: "Preisstufe 2 · P1D")], PassengerCategory.Adult).ZoneCount);
	}

	[Fact]
	public void A_journey_the_fares_say_nothing_about_is_not_claimed_as_covered()
	{
		TicketAdvice advice =
			TicketAdvisor.Advise(JourneyOf(TransitMode.Tram), [Fare(3.10m)], PassengerCategory.Adult);

		Assert.Null(advice.ZoneCount);
		Assert.Equal(TicketCoverage.Unknown, advice.Coverage);
	}

	[Fact]
	public void A_long_distance_leg_is_not_covered_by_the_deutschlandticket()
	{
		TicketAdvice advice =
			TicketAdvisor.Advise(
				JourneyOf(TransitMode.Tram, TransitMode.LongDistanceTrain),
				[
					Fare(3.10m, zones: "Dresden"),
					Fare(6.80m, FareKind.Day)],
				PassengerCategory.Adult);

		Assert.Equal(TicketCoverage.LongDistance, advice.Coverage);

		// Its break-even is not said either.
		Assert.Null(advice.DeutschlandTicketRides);
	}

	/// <summary>The VVO calls an IC a train like any other; between Dresden and Chemnitz it takes the Deutschlandticket, elsewhere not.</summary>
	[Theory]
	[InlineData(50.8402, 12.9306, TicketCoverage.WithinVerbund)]
	[InlineData(52.5251, 13.3694, TicketCoverage.LongDistance)]
	public void An_ic_takes_the_deutschlandticket_only_towards_chemnitz(double latitude, double longitude, TicketCoverage coverage)
	{
		TransitMode mode = VvoModeMapper.MapMode(new VvoMot { Type = "Train", Name = "IC 2270" });
		Station from = new() { Id = "1", Name = "Hauptbahnhof", Latitude = 51.0403, Longitude = 13.7317 };
		Station to = new() { Id = "2", Name = "Hbf", Latitude = latitude, Longitude = longitude };
		JourneyLeg leg = new() { Mode = mode, From = from, To = to, Line = new TransitLine { Name = "IC 2270", Mode = mode } };

		Assert.Equal(TransitMode.LongDistanceTrain, mode);
		Assert.Equal(coverage,
			TicketAdvisor.Advise(new Journey { Legs = [leg], From = from, To = to }, [Fare(9m, zones: "Dresden")], PassengerCategory.Adult).Coverage);
	}

	[Fact]
	public void The_advice_takes_the_passengers_own_single_fare()
	{
		TicketAdvice child =
			TicketAdvisor.Advise(
				JourneyOf(TransitMode.Tram),
				[
					Fare(1.70m, zones: "Dresden", passengers: PassengerCategory.Child),
					Fare(2.70m, zones: "Dresden", passengers: PassengerCategory.Adult)],
				PassengerCategory.Child);

		Assert.Equal(1.70m, child.SinglePrice);
	}

	/// <summary>The VVO's short-distance ticket allows no change, though the planner lists it for every journey.</summary>
	[Fact]
	public void A_short_distance_ticket_is_offered_only_without_a_change()
	{
		JourneyFare single = Fare(3.40m);
		JourneyFare hop = new() { Name = "4er-Karte Kurzstrecke", Kind = FareKind.Other, Price = 8.80m };

		Assert.Equal([single, hop], FareChoice.Usable([single, hop], 0));
		Assert.Equal([single], FareChoice.Usable([single, hop], 1));
	}

	[Fact]
	public void Nothing_is_advised_without_fares()
	{
		TicketAdvice advice = TicketAdvisor.Advise(JourneyOf(TransitMode.Tram), [], PassengerCategory.Adult);

		Assert.Null(advice.ZoneCount);
		Assert.Null(advice.SinglePrice);
		Assert.Null(advice.DayWinsFromRide);
		Assert.Null(advice.DeutschlandTicketRides);
		Assert.Equal(TicketCoverage.Unknown, advice.Coverage);
	}

	[Fact]
	public void The_named_ticket_list_beyond_the_two_prices_is_shown_as_the_provider_words_it()
	{
		var nothingBeyond =
			new VvoRoute
			{
				Price = "3,10",
				PriceDayTicket = "6,80",
				Tickets =
				[
					new VvoTicket { Name = "VVO Einzelfahrt", Price = "3,10" },
					new VvoTicket { Name = "VVO Tageskarte", Price = "6,80" }]
			};

		// The two named tickets are the two prices: the fares stay exactly the two.
		Assert.Equal([FareKind.Single, FareKind.Day],
			VvoFareMapper.Map(nothingBeyond).Select(fare => fare.Kind));

		var withWeek =
			new VvoRoute
			{
				Price = "3,10",
				PriceDayTicket = "6,80",
				Tickets =
				[
					new VvoTicket { Name = "VVO Einzelfahrt", Price = "3,10" },
					new VvoTicket { Name = "VVO Wochenkarte", Price = "24,50", NumberOfFareZones = "1 Tarifzone", FareZoneNames = "TZ Dresden (10)" }
				]
			};

		IReadOnlyList<JourneyFare> fares = VvoFareMapper.Map(withWeek);

		Assert.Equal(3, fares.Count);
		Assert.Equal("VVO Wochenkarte", fares[2].Name);
		Assert.Equal(FareKind.Other, fares[2].Kind);
		Assert.Equal(24.50m, fares[2].Price);
		Assert.Equal("Dresden", fares[2].Zones);

		// A named single at another price is also shown, but not as the single ticket; an unnamed one is not.
		var withOtherSingle =
			new VvoRoute
			{
				Price = "3,10",
				Tickets =
				[
					new VvoTicket { Name = "Einzelfahrt Bus", Price = "2,70" },
					new VvoTicket { Name = "   ", Price = "9,99" }]
			};

		fares = VvoFareMapper.Map(withOtherSingle);

		Assert.Equal(2, fares.Count);
		Assert.Equal("Einzelfahrt Bus", fares[1].Name);
		Assert.Equal(FareKind.Other, fares[1].Kind);
	}
}
