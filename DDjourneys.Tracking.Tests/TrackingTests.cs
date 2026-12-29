using DDjourneys.Core.Models;
using DDjourneys.Core.Providers.Vvo.Models;
using DDjourneys.Core.Services;
using DDjourneys.Core.Storage;
using DDjourneys.Core.Tracking;
using DDjourneys.Core.Tracking.Live;
using DDjourneys.Platforms.Windows;
using DDjourneys.Tracking.Schutzengel;
using System.Net;
using System.Text.Json;

namespace DDjourneys.Tracking.Tests;

public sealed class SchutzengelWatchlistTests
{
	private static readonly int[] OneAndTwo = [1, 2];

	private static readonly DateTimeOffset Base = new(2026, 10, 2, 8, 0, 0, TimeSpan.Zero);

	// ----- Walks at both ends -----

	[Fact]
	public void A_walk_to_the_first_stop_starts_the_journey_before_the_first_vehicle()
	{
		TripTimeline timeline = Parse(Trip(rideOneArrival: 10, secondDeparture: 15, realtimeArrival: null));
		int episodes = timeline.Episodes.Count;

		timeline.SetWalks(new TripWalks(300, "Home", 51.0, 13.7, 0, null, null, null));

		Assert.Equal(episodes + 1, timeline.Episodes.Count);
		Assert.True(timeline.Episodes[0].IsIndividual);
		Assert.Equal("Home", timeline.Episodes[0].From.Name);
		Assert.Equal(Base.AddMinutes(-5), timeline.Start);

		TripSnapshot walking = timeline.Calculate(Base.AddMinutes(-3));

		Assert.Equal(TrackingPhase.AtInterchange, walking.Phase);
		Assert.Equal(0, walking.EpisodeIndex);
		Assert.False(walking.IsFinalWalk);
		Assert.Equal(Base.AddMinutes(-5), walking.EpisodeStart!.Effective);
		Assert.Equal(Base, walking.EpisodeEnd!.Effective);
		Assert.Equal("11", walking.NextRide!.MotName);

		Assert.Equal(TripStage.NotStarted, timeline.Calculate(Base.AddMinutes(-6)).Stage);
		Assert.Equal(TrackingPhase.InProgress, timeline.Calculate(Base.AddMinutes(3)).Phase);
	}

	[Fact]
	public void A_walk_from_the_last_stop_ends_the_journey_at_the_destination()
	{
		TripTimeline timeline = Parse(Trip(rideOneArrival: 10, secondDeparture: 15, realtimeArrival: null));
		DateTimeOffset ridesEnd = timeline.End!.Value;

		timeline.SetWalks(new TripWalks(0, null, null, null, 240, "Office", 51.1, 13.8));

		Assert.Equal(ridesEnd.AddMinutes(4), timeline.End);

		TripSnapshot walking = timeline.Calculate(ridesEnd.AddMinutes(2));

		Assert.True(walking.IsFinalWalk);
		Assert.Equal(TrackingPhase.AtInterchange, walking.Phase);
		Assert.Equal("Office", walking.Destination);
		Assert.Equal("Office", walking.EpisodeEnd!.Name);
		Assert.Equal(ridesEnd, walking.EpisodeStart!.Effective);
		Assert.Equal(ridesEnd.AddMinutes(4), walking.EpisodeEnd.Effective);
		Assert.Null(walking.NextRide);

		Assert.Equal(TrackingPhase.Arrived, timeline.Calculate(ridesEnd.AddMinutes(5)).Phase);
	}

	/// <summary>Also after the missed vehicle has gone the search starts where the ride under way ends, not at the journey's start.</summary>
	[Fact]
	public void A_new_search_starts_where_the_ride_under_way_ends()
	{
		TripTimeline timeline = Parse(Trip(rideOneArrival: 10, secondDeparture: 15, realtimeArrival: null));

		Assert.Equal((null, 0), timeline.RecoveryPoint(timeline.Calculate(Base.AddMinutes(-3))));
		Assert.Equal((timeline.Episodes[0].To.Name, 1), timeline.RecoveryPoint(timeline.Calculate(Base.AddMinutes(3))));
		Assert.Equal((null, 0), timeline.RecoveryPoint(timeline.Calculate(timeline.End!.Value.AddMinutes(-1))));
	}

	[Fact]
	public void The_walks_can_be_set_again_and_taken_away()
	{
		TripTimeline timeline = Parse(Trip(rideOneArrival: 10, secondDeparture: 15, realtimeArrival: null));
		int episodes = timeline.Episodes.Count;
		var walks = new TripWalks(120, "A", null, null, 120, "B", null, null);

		timeline.SetWalks(walks);
		timeline.SetWalks(walks with { });

		Assert.Equal(episodes + 2, timeline.Episodes.Count);

		timeline.SetWalks(null);

		Assert.Equal(episodes, timeline.Episodes.Count);
		Assert.Equal(Base, timeline.Start);
	}

	// ----- Trip progress -----

	[Fact]
	public void Progress_follows_the_clock_between_stops()
	{
		TripTimeline timeline = Parse(Trip(rideOneArrival: 10, secondDeparture: 15, realtimeArrival: null));

		TripSnapshot before = timeline.Calculate(Base.AddMinutes(-5));
		TripSnapshot riding = timeline.Calculate(Base.AddMinutes(3));
		TripSnapshot after = timeline.Calculate(Base.AddMinutes(40));

		Assert.Equal(TripStage.NotStarted, before.Stage);
		Assert.Equal(TrackingPhase.Planned, before.Phase);

		Assert.Equal(TripStage.Riding, riding.Stage);
		Assert.Equal(TrackingPhase.InProgress, riding.Phase);
		Assert.Equal("11", riding.MotName);
		Assert.Equal("A", riding.CurrentStop);
		Assert.Equal("M", riding.NextStop);
		Assert.Null(riding.Risk);
		Assert.InRange(riding.Progress, 0.01, 0.5);

		Assert.Equal(TripStage.Arrived, after.Stage);
		Assert.Equal(TrackingPhase.Arrived, after.Phase);
		Assert.Equal(1.0, after.Progress, precision: 6);
	}

	[Fact]
	public void A_delayed_arrival_endangers_a_tight_change()
	{
		// Planned: arrive 08:10, leave 08:15, footpath needs 3 min. Real arrival 08:13:30 leaves 1:30 too little.
		TripTimeline timeline = Parse(Trip(rideOneArrival: 10, secondDeparture: 15, realtimeArrival: 13.5));

		TripSnapshot snapshot = timeline.Calculate(Base.AddMinutes(12));

		Assert.Equal(TrackingPhase.AtRisk, snapshot.Phase);
		Assert.NotNull(snapshot.Risk);
		Assert.False(snapshot.Risk!.Missed);
		Assert.Equal("B", snapshot.Risk.Station);
	}

	[Fact]
	public void A_connection_that_leaves_before_the_arrival_is_missed()
	{
		TripTimeline timeline = Parse(Trip(rideOneArrival: 10, secondDeparture: 15, realtimeArrival: 16));

		TripSnapshot snapshot = timeline.Calculate(Base.AddMinutes(12));

		Assert.Equal(TrackingPhase.AtRisk, snapshot.Phase);
		Assert.True(snapshot.Risk!.Missed);

		// The missed vehicle has left: the traveller is not in it, and does not arrive with it.
		foreach (double minutes in (double[])[15.5, 20, 40])
		{
			TripSnapshot later = timeline.Calculate(Base.AddMinutes(minutes));

			Assert.Equal(minutes < 16 ? 0 : 1, later.EpisodeIndex);
			Assert.True(later.Risk!.Missed);
		}

		Assert.False(timeline.Describe("p", Base.AddMinutes(40)).Segments[2].IsPassed);
	}

	[Fact]
	public void A_comfortable_change_is_no_risk()
	{
		TripTimeline timeline = Parse(Trip(rideOneArrival: 10, secondDeparture: 15, realtimeArrival: 11));

		TripSnapshot snapshot = timeline.Calculate(Base.AddMinutes(11.5));

		Assert.Null(snapshot.Risk);
		Assert.Equal(TrackingPhase.AtInterchange, snapshot.Phase);
	}

	[Fact]
	public void Updates_without_polyline_keep_the_known_one()
	{
		string withLine =
			"""
			{"data_version":1,"episodes":[{"type":"public","mot":{"name":"1","direction":"X"},
			"from":{"name":"A","scheduledTime":1000,"coords":{"lat":51.0,"lon":13.7}},
			"to":{"name":"B","scheduledTime":2000,"coords":{"lat":51.1,"lon":13.8}},
			"polyline":[{"lat":51.0,"lon":13.7},{"lat":51.1,"lon":13.8}]}]}
			""";

		string without =
			"""
			{"data_version":2,"episodes":[{"type":"public","mot":{"name":"1","direction":"X"},
			"from":{"name":"A","scheduledTime":1000},"to":{"name":"B","scheduledTime":2000}}]}
			""";

		TripTimeline first = Parse(withLine);

		using JsonDocument document = JsonDocument.Parse(without);

		Assert.True(TripTimeline.TryParse(document.RootElement, first, out TripTimeline second));
		Assert.Equal(2, second.DataVersion);
		Assert.Equal(2, second.Episodes[0].Polyline.Count);
	}

	// ----- Plan list, options, notices, time -----

	[Fact]
	public void Plan_list_is_parsed_from_array_and_wrapper_with_exact_ids()
	{
		const string plan =
			"""
			{"plan_id":"plan-17","active_trip_id":"t-1","deactivated":true,
			 "planOptions":{"type":"static","attentions":{"start":{"active":false,"timeBeforeSeconds":600},"change":false,"problem":true}}}
			""";

		foreach (string json in new[] { $"[{plan}]", $"{{\"plans\":[{plan}]}}" })
		{
			using JsonDocument document = JsonDocument.Parse(json);

			SchutzengelPlanInfo info = Assert.Single(SchutzengelPlanList.Parse(document.RootElement));

			Assert.Equal("plan-17", info.PlanId);
			Assert.Equal("t-1", info.ActiveTripId);
			Assert.True(info.Deactivated);
			Assert.False(info.Options.StartActive);
			Assert.Equal(600, info.Options.StartLeadSeconds);
			Assert.False(info.Options.Change);
			Assert.True(info.Options.Problem);
			Assert.Equal(TimeSpan.Zero, info.Options.StartLead);
		}
	}

	[Fact]
	public void Options_round_trip_through_the_payload()
	{
		SchutzengelOptions updated = SchutzengelOptions.Default.With(new WatchOptions(true, 10, false, true));

		string json = updated.ToPayload().ToJsonString();

		using JsonDocument document = JsonDocument.Parse(json);

		SchutzengelOptions parsed = SchutzengelOptions.Parse(document.RootElement);

		Assert.Equal(600, parsed.StartLeadSeconds);
		Assert.False(parsed.Change);
		Assert.Equal(new WatchOptions(true, 10, false, true), parsed.ToWatchOptions());
		Assert.Equal(TimeSpan.FromMinutes(10), parsed.StartLead);
	}

	[Fact]
	public void A_repeating_journey_round_trips_and_goes_back_to_once()
	{
		WatchOptions repeating = WatchOptions.Default.Toggle(DayOfWeek.Friday).Toggle(DayOfWeek.Monday);
		SchutzengelOptions sent = SchutzengelOptions.Default.With(repeating);

		Assert.Equal("periodic", sent.Type);
		Assert.Equal(["Monday", "Friday"], sent.Weekdays);

		using JsonDocument document = JsonDocument.Parse(sent.ToPayload().ToJsonString());

		Assert.Equal(repeating, SchutzengelOptions.Parse(document.RootElement).ToWatchOptions());

		SchutzengelOptions once = sent.With(repeating.Toggle(DayOfWeek.Monday).Toggle(DayOfWeek.Friday));

		Assert.Equal("static", once.Type);
		Assert.Null(once.Weekdays);
		Assert.Equal([DayOfWeek.Sunday], WatchOptions.RepeatChoices(DayOfWeek.Sunday));
		Assert.Equal(5, WatchOptions.RepeatChoices(DayOfWeek.Wednesday).Count);
	}

	[Fact]
	public void Notices_are_chronological_and_classified()
	{
		using JsonDocument document =
			JsonDocument.Parse(
				"""
				[{"title":"Info","message":"Anschluss gefährdet","notificationTime":2000},
				 {"title":"Info","message":"Fahrt fällt aus","notificationTime":3000},
				 {"title":"Hinweis","message":"Kleine Verspätung","notificationTime":1000},
				 {"title":"","message":""}]
				""");

		IReadOnlyList<SchutzengelNotice> notices = SchutzengelNotices.Parse(document.RootElement);

		Assert.Equal(3, notices.Count);
		Assert.Equal(SchutzengelNoticeSeverity.Information, notices[0].Severity);
		Assert.Equal(SchutzengelNoticeSeverity.ConnectionRisk, notices[1].Severity);
		Assert.Equal(SchutzengelNoticeSeverity.Cancellation, notices[2].Severity);
	}

	[Fact]
	public void Timestamps_accept_milliseconds_seconds_and_iso()
	{
		DateTimeOffset expected = new(2026, 10, 2, 8, 0, 0, TimeSpan.Zero);

		foreach (string json in new[]
		{
			expected.ToUnixTimeMilliseconds().ToString(),
			expected.ToUnixTimeSeconds().ToString(),
			$"\"{expected:O}\""
		})
		{
			using JsonDocument document = JsonDocument.Parse(json);

			Assert.Equal(expected, SchutzengelTime.Read(document.RootElement));
		}
	}

	// ----- Fingerprint -----

	[Fact]
	public void Fingerprint_ignores_walking_and_realtime_and_matches_the_raw_data_summary()
	{
		DateTimeOffset departure = Base.AddHours(1);
		DateTimeOffset arrival = Base.AddHours(2);

		Journey journey = BuildJourney(departure, arrival, realtimeDelay: TimeSpan.FromMinutes(4));
		Journey delayed = BuildJourney(departure, arrival, realtimeDelay: TimeSpan.FromMinutes(9));

		string? key = JourneyFingerprint.Of(journey);

		Assert.NotNull(key);
		Assert.Equal(key, JourneyFingerprint.Of(delayed));
		Assert.Equal(
			JourneyFingerprint.Compose(departure.ToUnixTimeMilliseconds(), arrival.ToUnixTimeMilliseconds(),
				["11"]),
			key);
	}

	[Fact]
	public void A_journey_without_rides_has_no_fingerprint()
	{
		var journey =
			new Journey
			{
				From = Station("a"),
				To = Station("b"),
				Legs =
				[
					new JourneyLeg { Mode = TransitMode.Walk, From = Station("a"), To = Station("b") }]
			};

		Assert.Null(JourneyFingerprint.Of(journey));
	}

	// ----- Broadcaster -----

	[Fact]
	public async Task Every_subscriber_receives_every_event()
	{
		var broadcaster = new TrackingEventBroadcaster<int>();
		using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(5));

		async Task<List<int>> Collect()
		{
			List<int> items = [];

			await foreach (int item in broadcaster.SubscribeAsync(cancellation.Token))
			{
				items.Add(item);

				if (items.Count == 2) break;
			}

			return items;
		}

		Task<List<int>> first = Collect();
		Task<List<int>> second = Collect();

		// Subscriptions register when enumeration starts.
		await Task.Delay(100, cancellation.Token);

		broadcaster.Publish(1);
		broadcaster.Publish(2);

		Assert.Equal(OneAndTwo, await first);
		Assert.Equal(OneAndTwo, await second);
	}

	// ----- Transport -----

	[Fact]
	public async Task Unchanged_realtime_and_empty_notifications_are_visible_as_status_codes()
	{
		var statuses = new Queue<HttpStatusCode>([HttpStatusCode.Created, HttpStatusCode.NoContent]);
		List<HttpRequestMessage> requests = [];

		var api =
			new SchutzengelApi(
				new HttpClient(new StubHandler(request =>
				{
					requests.Add(request);

					return new HttpResponseMessage(statuses.Dequeue());
				})));

		api.Authenticate("token");

		using SchutzengelResponse realtime = await api.FetchRealtimeAsync("trip", "7", 2, TestContext.Current.CancellationToken);
		using SchutzengelResponse notifications = await api.FetchNotificationsAsync("trip", "7", 2, TestContext.Current.CancellationToken);

		Assert.Equal(HttpStatusCode.Created, realtime.StatusCode);
		Assert.Equal(HttpStatusCode.NoContent, notifications.StatusCode);

		Assert.All(
			requests,
			request =>
			{
				Assert.Equal("trip", request.Headers.GetValues("trip_id").Single());
				Assert.Equal("7", request.Headers.GetValues("data_version").Single());
				Assert.Equal("2", request.Headers.GetValues("notification_count").Single());
			});
	}

	[Fact]
	public async Task Server_time_is_read_as_a_bare_number()
	{
		var api =
			new SchutzengelApi(
				new HttpClient(new StubHandler(_ =>
					new HttpResponseMessage(HttpStatusCode.OK)
					{
						Content = new StringContent(Base.ToUnixTimeMilliseconds().ToString())
					})));

		api.Authenticate("token");

		using JsonDocument time = await api.GetServerTimeAsync(TestContext.Current.CancellationToken);

		TimeSpan? offset = SchutzengelTime.ReadServerOffset(time.RootElement, Base.AddSeconds(-30));

		Assert.Equal(TimeSpan.FromSeconds(30), offset);
	}

	// ----- Helpers -----

	private static TripTimeline Parse(string json)
	{
		using JsonDocument document = JsonDocument.Parse(json);

		Assert.True(TripTimeline.TryParse(document.RootElement, null, out TripTimeline timeline));

		return timeline;
	}

	/// <summary>
	/// Ride A→M→B (08:00 – <paramref name="rideOneArrival"/>), a three minute footpath at B,
	/// and ride B→C (<paramref name="secondDeparture"/> – +15 min).
	/// </summary>
	private static string Trip(double rideOneArrival, double secondDeparture, double? realtimeArrival)
	{
		static long Ms(double minutes) => Base.AddMinutes(minutes).ToUnixTimeMilliseconds();

		string realtime = realtimeArrival is { } value ? $",\"realtime\":{Ms(value)}" : string.Empty;

		return
			$$"""
			{"data_version":3,"episodes":[
			 {"type":"public","mot":{"name":"11","direction":"Zschertnitz"},
			  "from":{"name":"A","scheduledTime":{{Ms(0)}} },
			  "to":{"name":"B","scheduledTime":{{Ms(rideOneArrival)}}{{realtime}} },
			  "allStations":[
			   {"name":"A","scheduledTime":{{Ms(0)}} },
			   {"name":"M","scheduledTime":{{Ms(rideOneArrival / 2)}} },
			   {"name":"B","scheduledTime":{{Ms(rideOneArrival)}}{{realtime}} }]},
			 {"type":"individual","durationSeconds":180,
			  "from":{"name":"B","scheduledTime":{{Ms(rideOneArrival)}} },
			  "to":{"name":"B","scheduledTime":{{Ms(secondDeparture)}} } },
			 {"type":"public","mot":{"name":"7","direction":"Pennrich"},
			  "from":{"name":"B","scheduledTime":{{Ms(secondDeparture)}} },
			  "to":{"name":"C","scheduledTime":{{Ms(secondDeparture + 15)}} },
			  "allStations":[
			   {"name":"B","scheduledTime":{{Ms(secondDeparture)}} },
			   {"name":"C","scheduledTime":{{Ms(secondDeparture + 15)}} }]}]}
			""";
	}

	private static Journey BuildJourney(DateTimeOffset departure, DateTimeOffset arrival, TimeSpan realtimeDelay) =>
		new()
		{
			From = Station("a"),
			To = Station("b"),
			Legs =
			[
				new JourneyLeg
				{
					Mode = TransitMode.Walk,
					From = Station("a"),
					To = Station("a2"),
					ScheduledDeparture = departure.AddMinutes(-5),
					ScheduledArrival = departure
				},
				new JourneyLeg
				{
					Mode = TransitMode.Tram,
					From = Station("a2"),
					To = Station("b"),
					ScheduledDeparture = departure,
					RealtimeDeparture = departure + realtimeDelay,
					ScheduledArrival = arrival,
					RealtimeArrival = arrival + realtimeDelay,
					Line = new TransitLine { Name = "11", Mode = TransitMode.Tram }
				}]
		};

	private static Station Station(string id) => new() { Id = id, Name = id, Place = "Dresden" };

	private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
	{
		protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
			CancellationToken cancellationToken) => Task.FromResult(respond(request));
	}
}

public sealed class SchutzengelTrackerContractTests
{
	private static readonly string[] ExpectedRequestPaths =
	[
		"serverTime",
		"plansMinimal",
		"planRealtime?trip_id=trip%209",
		"notifications?trip_id=trip%209",
		"planSetOptions",
		"activatePlan"];

	[Fact]
	public async Task Account_creation_uses_documented_path_and_returns_plain_token()
	{
		var handler =
			new RecordingHandler(
				_ =>
					new HttpResponseMessage(HttpStatusCode.OK)
					{
						Content = new StringContent("anonymous-token")
					});

		var api = new SchutzengelApi(new HttpClient(handler));

		string token = await api.CreateAccountAsync(CancellationToken.None);

		Assert.Equal("anonymous-token", token);

		Assert.Equal(
			"https://m.dvb.de/schutzengel/api/create-account",
			handler.Requests.Single().Uri);

		Assert.Equal(HttpMethod.Post, handler.Requests.Single().Method);
	}

	[Fact]
	public async Task Authenticated_requests_use_Authentication_bearer_header_and_plan_payload()
	{
		var handler =
			new RecordingHandler(
				_ =>
					new HttpResponseMessage(HttpStatusCode.OK)
					{
						Content = new StringContent("{\"plan_id\":\"p-42\",\"trip_id\":\"t-42\"}")
					});

		var api = new SchutzengelApi(new HttpClient(handler));

		api.Authenticate("anonymous-token");

		using var result = await api.CreatePlanAsync("{\"legs\":[]}", CancellationToken.None);

		Assert.Equal(
			"https://m.dvb.de/schutzengel/plans",
			handler.Requests.Single().Uri);

		Assert.Equal("Bearer anonymous-token", handler.Requests.Single().Authentication);

		Assert.Contains("\"legs\":[]", handler.Requests.Single().Body);

		Assert.Equal("p-42", result.RootElement.GetProperty("plan_id").GetString());
	}

	[Fact]
	public void Journey_translation_uses_the_actual_schutzengel_schema()
	{
		DateTimeOffset departure = new(2026, 10, 2, 8, 0, 0, TimeSpan.FromHours(2));

		Station from = Station("a", "Origin", 51.0400, 13.7000);

		Station to = Station("z", "Destination", 51.0500, 13.7100);

		var journey =
			new Journey
			{
				Id = "journey-7",
				From = from,
				To = to,
				Legs =
				[
					new JourneyLeg
					{
						Id = "0",
						Mode = TransitMode.Tram,
						From = from,
						To = to,
						Stops =
						[
							new StopTime { Station = from, ScheduledDeparture = departure },
							new StopTime { Station = to, ScheduledArrival = departure.AddMinutes(10) }],
						Path =
						[
							(51.0400, 13.7000),
							(51.0450, 13.7050),
							(51.0500, 13.7100)],
						ScheduledDeparture = departure,
						ScheduledArrival = departure.AddMinutes(10),
						Line =
							new TransitLine
							{
								Name = "3",
								Mode = TransitMode.Tram,
								Destination = "Destination"
							}
					}]
			};

		System.Text.Json.Nodes.JsonObject rawData = new() { ["source"] = "test" };

		using JsonDocument plan = JsonDocument.Parse(SchutzengelPlanTranslator.Serialize(journey, rawData));

		JsonElement root = plan.RootElement;

		Assert.False(root.TryGetProperty("trip_reference", out _));

		Assert.Equal("test", root.GetProperty("rawData").GetProperty("source").GetString());

		JsonElement episode = root.GetProperty("journey").GetProperty("episodes")[0];

		Assert.Equal("public", episode.GetProperty("type").GetString());

		Assert.Equal("vvo", episode.GetProperty("api").GetString());

		Assert.Equal("0", episode.GetProperty("id").GetString());

		Assert.Equal("TRAM", episode.GetProperty("mot").GetProperty("type").GetString());

		Assert.Equal("3", episode.GetProperty("mot").GetProperty("name").GetString());

		Assert.Equal(2, episode.GetProperty("allStations").GetArrayLength());

		Assert.Equal("a", episode.GetProperty("from").GetProperty("id").GetString());

		Assert.Equal("z", episode.GetProperty("to").GetProperty("id").GetString());

		JsonElement polyline = episode.GetProperty("polyline");

		Assert.Equal(3, polyline.GetArrayLength());

		Assert.Equal(51.0450, polyline[1].GetProperty("lat").GetDouble(), precision: 6);

		Assert.Equal(13.7050, polyline[1].GetProperty("lon").GetDouble(), precision: 6);
	}

	[Fact]
	public void Vvo_raw_data_reconstructs_provider_native_connection_shape()
	{
		DateTimeOffset departure = new(2026, 10, 2, 8, 0, 0, TimeSpan.Zero);

		Station from = Station("a", "Origin", 51.0400, 13.7000);

		Station to = Station("z", "Destination", 51.0500, 13.7100);

		var journey =
			new Journey
			{
				Id = "0",
				From = from,
				To = to,
				Legs =
				[
					new JourneyLeg
					{
						Id = "0",
						Mode = TransitMode.Tram,
						From = from,
						To = to,
						Stops =
						[
							new StopTime { Station = from, ScheduledDeparture = departure },
							new StopTime { Station = to, ScheduledArrival = departure.AddMinutes(10) }],
						Path =
						[
							(51.0400, 13.7000),
							(51.0500, 13.7100)],
						ScheduledDeparture = departure,
						ScheduledArrival = departure.AddMinutes(10),
						Line =
							new TransitLine
							{
								Name = "3",
								Mode = TransitMode.Tram,
								Destination = "Destination"
							}
					}]
			};

		var route =
			new VvoRoute
			{
				RouteId = 12,
				Price = "3,60",
				Net = "voe",
				NumberOfFareZones = "1 Tarifzone",
				FareZoneOrigin = 10,
				FareZoneDestination = 10,
				FareZoneNames = "TZ Dresden (10)",
				Duration = 10,
				PartialRoutes =
				[
					new VvoPartialRoute
					{
						PartialRouteId = 0,
						Duration = 10,
						Mot = new VvoMot { Type = "Tram", Name = "3", Direction = "Destination" },
						RegularStops =
						[
							new VvoStop
							{
								DataId = "a",
								Name = "Origin",
								Place = "Dresden",
								Type = "Stop",
								DepartureTime = departure,
								ArrivalTime = departure,
								Latitude = 4500000,
								Longitude = 5650000
							},
							new VvoStop
							{
								DataId = "z",
								Name = "Destination",
								Place = "Dresden",
								Type = "Stop",
								ArrivalTime = departure.AddMinutes(10),
								DepartureTime = departure.AddMinutes(10),
								Latitude = 4501000,
								Longitude = 5651000
							}]
					}]
			};

		System.Text.Json.Nodes.JsonObject raw = SchutzengelRawDataTranslator.Translate(route, journey,
			"session-1", new VvoStatus { Code = "Ok" });

		using JsonDocument document = JsonDocument.Parse(raw.ToJsonString());

		JsonElement root = document.RootElement;

		Assert.Equal("12", root.GetProperty("id").GetString());

		Assert.Equal(360, root.GetProperty("price").GetInt32());

		Assert.Equal("voe", root.GetProperty("tariffInformation").GetProperty("network").GetString());

		JsonElement partial = root.GetProperty("partialConnections")[0];

		Assert.Equal(1, partial.GetProperty("mot").GetProperty("type").GetInt32());

		Assert.Equal(0, partial.GetProperty("mot").GetProperty("category").GetInt32());

		JsonElement node = partial.GetProperty("nodes")[0];

		Assert.Equal(51.0400, node.GetProperty("location").GetProperty("latitude").GetDouble(), precision: 6);

		Assert.Equal(1, node.GetProperty("location").GetProperty("projection").GetInt32());

		Assert.Equal("session-1", root.GetProperty("sessionId").GetString());
	}

	[Fact]
	public async Task Deactivation_and_delete_use_separate_lifecycle_endpoints()
	{
		var handler =
			new RecordingHandler(
				_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") });

		var api = new SchutzengelApi(new HttpClient(handler));

		api.Authenticate("token");

		using var paused = await api.DeactivateAsync("p-1", CancellationToken.None);

		using var deleted = await api.DeletePlanAsync("p-1", CancellationToken.None);

		using var allDeleted = await api.DeleteAllPlansAsync(CancellationToken.None);

		Assert.EndsWith("/schutzengel/deactivatePlan", handler.Requests[0].Uri);

		Assert.Equal(HttpMethod.Delete, handler.Requests[1].Method);

		Assert.EndsWith("/schutzengel/plan", handler.Requests[1].Uri);

		using JsonDocument deleteBody = JsonDocument.Parse(handler.Requests[1].Body);

		Assert.Equal("p-1", deleteBody.RootElement.GetProperty("plan_id").GetString());

		Assert.Equal(HttpMethod.Delete, handler.Requests[2].Method);

		Assert.EndsWith("/schutzengel/allPlans", handler.Requests[2].Uri);
	}

	[Fact]
	public async Task Remaining_service_calls_use_the_documented_endpoint_names_and_bearer_header()
	{
		var handler =
			new RecordingHandler(
				_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") });

		var api = new SchutzengelApi(new HttpClient(handler));

		api.Authenticate("token-9");

		using var time = await api.GetServerTimeAsync(TestContext.Current.CancellationToken);

		using var all = await api.GetAllPlansAsync(TestContext.Current.CancellationToken);

		using var realtime = await api.GetRealtimeAsync("trip 9", TestContext.Current.CancellationToken);

		using var notifications =
			await api.GetNotificationsAsync("trip 9", TestContext.Current.CancellationToken);

		using var options = await api.SetOptionsAsync("plan-9", SchutzengelOptions.Default,
			TestContext.Current.CancellationToken);

		using var activated = await api.ActivateAsync("plan-9", TestContext.Current.CancellationToken);

		Assert.Equal(
			ExpectedRequestPaths,
			handler.Requests
				.Select(request => new Uri(request.Uri).PathAndQuery.Split('/').Last()).ToArray());

		Assert.All(handler.Requests, request => Assert.Equal("Bearer token-9", request.Authentication));
	}

	[Fact]
	public async Task Windows_tracker_is_a_noop_and_reports_unavailable()
	{
		var tracker = new NoOpJourneyTracker();

		var journey =
			new Journey
			{
				From = Station("from", "Start"),
				To = Station("to", "End"),
				Legs =
					[]
			};

		Assert.False(tracker.IsAvailable);

		Assert.Empty(tracker.Watched);

		Assert.Null(tracker.Find(journey));

		Assert.False(await tracker.CanNotifyAsync(TestContext.Current.CancellationToken));

		await Assert.ThrowsAsync<NotSupportedException>(
			() => tracker.FollowAsync(journey, cancellationToken: TestContext.Current.CancellationToken));

		await tracker.RefreshAsync(TestContext.Current.CancellationToken);

		await tracker.DeleteAllAsync(TestContext.Current.CancellationToken);

		await foreach (JourneyTrackingEvent _ in
			tracker.Events)
		{
			Assert.Fail("No-op tracker must not emit updates.");
		}
	}

	private static Station Station(string id, string name, double? latitude = null, double? longitude = null)
	{
		return new Station
		{
			Id = id,
			Name = name,
			Place = "Dresden",
			Latitude = latitude,
			Longitude = longitude
		};
	}

	private sealed class RecordingHandler(Func< HttpRequestMessage, HttpResponseMessage> responseFactory) :
		HttpMessageHandler
	{
		public List<CapturedRequest> Requests { get; } = [];

		private readonly Func<
			HttpRequestMessage,
			HttpResponseMessage> _responseFactory = responseFactory;

		protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
			CancellationToken cancellationToken)
		{
			Requests.Add(
				new CapturedRequest(
					request.Method,
					request.RequestUri!.ToString(),
					request.Headers.TryGetValues("Authentication", out var values) ? values.Single() : null,
					request.Content is null
						? string.Empty
						: await request.Content.ReadAsStringAsync(cancellationToken)));

			return _responseFactory(request);
		}
	}

	private sealed record CapturedRequest(HttpMethod Method, string Uri, string? Authentication, string Body);
}

/// <summary>The stored endpoints of followed journeys: what a recovery search replans from.</summary>
public sealed class FollowedEndpointListTests
{
	private static readonly Location Home =
		new()
		{
			Id = "33000037",
			Name = "Hauptbahnhof",
			Place = "Dresden",
			Latitude = 51.05,
			Longitude = 13.73,
			Kind = PlaceKind.Stop
		};

	private static readonly Location Work = new() { Id = "33000742", Name = "Löbtau", Kind = PlaceKind.Stop };

	[Fact]
	public void Stopovers_ahead_and_the_goal_survive_a_round_trip()
	{
		var endpoints =
			new List<FollowedEndpoint> { new("part-1", Home, Work, Ahead: [new Stopover(Work, 30), new Stopover(Home)], Goal: Home) };

		FollowedEndpoint read = Assert.Single(FollowedEndpointList.Parse(FollowedEndpointList.Write(endpoints)));

		Assert.Equal(2, read.StopoversAfter(0).Count);
		Assert.Equal("Löbtau", read.StopoversAfter(0)[0].Place.Name);
		Assert.Equal(30, read.StopoversAfter(0)[0].Minutes);
		Assert.Equal(1, read.StopoversAfter(0)[1].Minutes);
		Assert.Equal("Hauptbahnhof", read.Destination!.Name);
	}

	[Fact]
	public void An_older_entry_gives_its_single_stopover_and_its_own_end()
	{
		var old = new FollowedEndpoint("plan", Home, Work, Home);

		Assert.Equal("Hauptbahnhof", Assert.Single(old.StopoversAfter(0)).Place.Name);
		Assert.Equal("Löbtau", old.Destination!.Name);
	}

	[Fact]
	public void Endpoints_survive_a_round_trip()
	{
		var endpoints =
			new List<FollowedEndpoint> { new("plan-1", Home, Work), new("plan-2", Work, Home, Home) };

		IReadOnlyList<FollowedEndpoint> read = FollowedEndpointList.Parse(FollowedEndpointList.Write(endpoints));

		Assert.Equal(2, read.Count);
		Assert.Equal("plan-1", read[0].PlanId);
		Assert.Equal("Hauptbahnhof", read[0].From!.Name);
		Assert.Equal("Löbtau", read[0].To!.Name);
		Assert.Null(read[0].Via);
		Assert.Equal("plan-2", read[1].PlanId);
		Assert.NotNull(read[1].Via);
		Assert.Equal(51.05, read[1].Via!.Latitude);
	}

	[Fact]
	public void A_stopover_already_behind_is_not_searched_again()
	{
		string json = FollowedEndpointList.Write([new("plan-1", Home, Work, Ahead: [new Stopover(Work, 30)], PassedAfter: 2)]);
		FollowedEndpoint read = Assert.Single(FollowedEndpointList.Parse(json));

		Assert.Equal(30, Assert.Single(read.StopoversAfter(1)).Minutes);
		Assert.Empty(read.StopoversAfter(2));
	}

	[Fact]
	public void Absent_ends_read_as_null_and_survive_next_to_present_ones()
	{
		// A journey followed before the store existed has no entry; one with only a start still helps.
		IReadOnlyList<FollowedEndpoint> read = FollowedEndpointList.Parse(
			FollowedEndpointList.Write([new("plan-3", Home, null)]));

		FollowedEndpoint only = Assert.Single(read);
		Assert.Equal("plan-3", only.PlanId);
		Assert.NotNull(only.From);
		Assert.Null(only.To);
		Assert.Null(only.Via);
	}

	[Fact]
	public void Entries_that_do_not_fit_cost_themselves_not_the_list()
	{
		string json =
			"""{"v":2,"items":[{"PlanId":"plan-1","From":{"Name":"Hauptbahnhof","Id":"1","Kind":"Stop"}},{"nothing":"here"},{"PlanId":"plan-2"}]}""";

		IReadOnlyList<FollowedEndpoint> read = FollowedEndpointList.Parse(json);

		Assert.Single(read);
		Assert.Equal("plan-1", read[0].PlanId);
	}

	[Fact]
	public void Forgetting_a_plan_drops_only_its_entry()
	{
		var endpoints = new List<FollowedEndpoint> { new("plan-1", Home, Work), new("plan-2", Work, Home) };

		IReadOnlyList<FollowedEndpoint> kept = FollowedEndpointList.Without(endpoints, "plan-1");

		FollowedEndpoint only = Assert.Single(kept);
		Assert.Equal("plan-2", only.PlanId);
		Assert.Empty(FollowedEndpointList.Without(kept, "plan-2"));
	Assert.Equal(2, FollowedEndpointList.Without(endpoints, "plan-x").Count);
	}
}

/// <summary>
/// The watched lines: the stored lists (round-trip, provider scoping), the disruption state of a line
/// (fingerprint, change detection), the watch set of a check (stored + ephemeral union) and the skipped-stop
/// logic of the line-course diversions.
/// </summary>
public sealed class WatchedLineListTests
{
	[Fact]
	public void Watched_lines_survive_a_round_trip()
	{
		var lines = new List<WatchedLine> { new("vvo", "S 1"), new("trias-vvo", "11") };

		IReadOnlyList<WatchedLine> read = WatchedLineList.Parse(WatchedLineList.Write(lines));

		Assert.Equal(2, read.Count);
		Assert.Equal("vvo", read[0].ProviderId);
		Assert.Equal("S 1", read[0].Name);
		Assert.Equal("trias-vvo", read[1].ProviderId);
		Assert.Equal("11", read[1].Name);
	}

	[Fact]
	public void Entries_that_do_not_fit_cost_themselves_not_the_list()
	{
		string json =
			"""{"v":2,"items":[{"ProviderId":"vvo","Name":"11"},{"nothing":"here"},{"Name":"12"}]}""";

		IReadOnlyList<WatchedLine> read = WatchedLineList.Parse(json);

		WatchedLine only = Assert.Single(read);
		Assert.Equal("vvo", only.ProviderId);
		Assert.Equal("11", only.Name);
	}

	[Fact]
	public void The_same_line_rule_tells_membership_and_toggling()
	{
		List<WatchedLine> lines = [new("vvo", "S 1")];

		Assert.True(WatchedLineList.Contains(lines, "vvo", "s1"));
		Assert.True(WatchedLineList.Contains(lines, "VVO", "S  1"));
		Assert.False(WatchedLineList.Contains(lines, "vvo", "S 2"));
		Assert.False(WatchedLineList.Contains(lines, "trias-vvo", "S 1"));

		IReadOnlyList<WatchedLine> watched = WatchedLineList.With(lines, "vvo", "61", true);
		Assert.Equal(2, watched.Count);

		// Watching the same line again under another spelling replaces, never doubles.
		IReadOnlyList<WatchedLine> again = WatchedLineList.With(watched, "vvo", "s 1", true);
		Assert.Equal(2, again.Count);

		IReadOnlyList<WatchedLine> forgotten = WatchedLineList.With(again, "vvo", "S1", false);
		WatchedLine only = Assert.Single(forgotten);
		Assert.Equal("61", only.Name);
	}

	[Fact]
	public void Provider_scoping_keeps_other_providers_lines()
	{
		List<WatchedLine> lines = [new("vvo", "11"), new("trias-vvo", "11")];

		IReadOnlyList<WatchedLine> kept = WatchedLineList.With(lines, "vvo", "11", false);

		WatchedLine only = Assert.Single(kept);
		Assert.Equal("trias-vvo", only.ProviderId);
	}

	[Fact]
	public void States_survive_a_round_trip_and_tolerate_a_missing_fingerprint()
	{
		string written =
			WatchedLineStateList.Write(
			[
					new WatchedLineState("vvo", "S1", "ABC"),
					new WatchedLineState("vvo", "11", "")]);

		IReadOnlyList<WatchedLineState> read = WatchedLineStateList.Parse(written);

		Assert.Equal(2, read.Count);
		Assert.Equal("ABC", read[0].Fingerprint);
		Assert.Equal(string.Empty, read[1].Fingerprint);

		// A stored entry without a fingerprint (an older write) still reads.
		string json =
			"""{"v":2,"items":[{"ProviderId":"vvo","Line":"11"},{"ProviderId":"vvo","Line":"61","Fingerprint":"X"}]}""";

		IReadOnlyList<WatchedLineState> partial = WatchedLineStateList.Parse(json);

		Assert.Equal(2, partial.Count);
		Assert.Equal(string.Empty, partial[0].Fingerprint);
		Assert.Equal("X", partial[1].Fingerprint);
	}
}

public sealed class LineDisruptionsTests
{
	private static readonly DateTimeOffset Now = new(2026, 10, 5, 12, 0, 0, TimeSpan.FromHours(2));

	private static Disruption Change(string id, string line, string? title = null,
		DateTimeOffset? published = null, DateTimeOffset? begin = null, DateTimeOffset? end = null) =>
		new()
		{
			Id = id,
			Title = title ?? id,
			Lines =
			[
					new DisruptionLine { Id = "line-" + line, Name = line }],
			Published = published,
			Periods = begin is null && end is null ? [] : [new DisruptionPeriod { Begin = begin, End = end }]
		};

	[Fact]
	public void A_change_names_a_line_under_the_same_line_rule_and_only_while_active()
	{
		Disruption active = Change("a", "S 1", begin: Now.AddHours(-1), end: Now.AddHours(1));
		Disruption over = Change("b", "S 1", begin: Now.AddHours(-3), end: Now.AddHours(-2));
		Disruption other = Change("c", "S 2", begin: Now.AddHours(-1), end: Now.AddHours(1));

		// AffectsLine matches names only; whether a change is current is the caller's filter (see Report).
		Assert.True(LineDisruptions.AffectsLine(active, "s1"));
		Assert.True(LineDisruptions.AffectsLine(over, "s1"));
		Assert.False(LineDisruptions.AffectsLine(other, "s1"));

		IReadOnlyList<LineDisruptionReport> reports =
			LineDisruptions.Report(["S 1"], [active, over, other], Now);

		LineDisruptionReport report = Assert.Single(reports);
		Assert.True(report.HasActive);
		Assert.Same(active, Assert.Single(report.Active));
	}

	[Fact]
	public void The_fingerprint_is_stable_regardless_of_order_and_follows_every_change()
	{
		Disruption first = Change("a", "11", published: Now.AddDays(-2));
		Disruption second = Change("b", "11", published: Now.AddDays(-1));

		string one = LineDisruptions.Fingerprint([first, second]);
		string two = LineDisruptions.Fingerprint([second, first]);

		Assert.Equal(one, two);

		// Added, removed, re-published: every one of them is a change.
		Assert.NotEqual(one, LineDisruptions.Fingerprint([first]));
		Assert.NotEqual(one, LineDisruptions.Fingerprint([first, second, Change("c", "11")]));
		Assert.NotEqual(one, LineDisruptions.Fingerprint([first, Change("b", "11", published: Now)]));

		// The same set read again says nothing.
		Assert.Equal(one, LineDisruptions.Fingerprint([Change("a", "11", published: Now.AddDays(-2)), second]));
	}

	[Fact]
	public void The_first_sight_of_a_line_is_a_baseline_and_every_later_move_is_a_change()
	{
		IReadOnlyList<LineDisruptionReport> before =
			LineDisruptions.Report(["11"], [Change("a", "11", published: Now)], Now);

		// No stored state: the baseline, not news.
		LineDisruptionChange baseline = Assert.Single(LineDisruptions.Diff([], "vvo", before));
		Assert.Equal(LineDisruptionChangeKind.FirstSeen, baseline.Kind);

		// The same state again: nothing.
		List<WatchedLineState> state =
		[
			new("vvo", "11", before[0].Fingerprint)];
		Assert.Empty(LineDisruptions.Diff(state, "vvo", before));

		// The disruptions moved on: a change.
		IReadOnlyList<LineDisruptionReport> after = LineDisruptions.Report(["11"],
			[Change("a", "11", published: Now), Change("b", "11", published: Now)], Now);

		LineDisruptionChange changed = Assert.Single(LineDisruptions.Diff(state, "vvo", after));
		Assert.Equal(LineDisruptionChangeKind.Changed, changed.Kind);
		Assert.Equal(2, changed.Active.Count);

		// The state of a line that is no longer watched is not news: the only entry names the new line.
		IReadOnlyList<LineDisruptionChange> moved =
				LineDisruptions.Diff(state, "vvo", LineDisruptions.Report(["61"], [], Now));

		LineDisruptionChange first = Assert.Single(moved);
		Assert.Equal("61", first.LineName);
		Assert.Equal(LineDisruptionChangeKind.FirstSeen, first.Kind);

		// Another provider's state never matches.
		Assert.Single(LineDisruptions.Diff(state, "trias-vvo", before));
	}

	[Fact]
	public void The_watch_set_unions_stored_and_ephemeral_lines_without_doubles()
	{
		List<WatchedLine> stored =
		[
				new("vvo", "S 1"),
				new("trias-vvo", "11")];

		IReadOnlyList<string> watchSet = LineDisruptions.WatchSet(stored, "vvo", ["s1", "61", "", "85"]);

		Assert.Equal(["61", "85", "S1"], watchSet);
		Assert.Empty(LineDisruptions.WatchSet([], "vvo", []));
	}
}

public sealed class LineDiversionsTests
{
	private static readonly DateTimeOffset Now = new(2026, 10, 5, 12, 0, 0, TimeSpan.FromHours(2));

	[Fact]
	public void Active_changes_of_a_line_follow_validity_and_the_same_line_rule()
	{
		Disruption active = new() { Id = "a", Title = "Umleitung", Lines = [new DisruptionLine { Id = "l", Name = "11" }] };
		Disruption inactive =
			new()
			{
					Id = "b",
					Title = "Alt",
					Lines = [new DisruptionLine { Id = "l2", Name = "11" }],
					Periods = [new DisruptionPeriod { Begin = Now.AddDays(-5), End = Now.AddDays(-1) }]
			};
		Disruption other = new() { Id = "c", Title = "Woanders", Lines = [new DisruptionLine { Id = "l3", Name = "61" }] };

		IReadOnlyList<Disruption> changes =
			LineDiversions.ActiveChangesOf([active, inactive, other], "11", Now);

		Assert.Same(active, Assert.Single(changes));
		Assert.Empty(LineDiversions.ActiveChangesOf([active], "61", Now));
	}

	[Fact]
	public void The_notice_text_leads_with_the_title_and_keeps_the_description()
	{
		Disruption change =
			new() { Id = "a", Title = "Umleitung Linie 11", Description = "Die Haltestellen fallen aus." };

		Assert.Equal("Umleitung Linie 11\n\nDie Haltestellen fallen aus.", LineDiversions.NoticeText(change));

		Disruption bare = new() { Id = "b", Title = "Nur der Titel" };

		Assert.Equal("Nur der Titel", LineDiversions.NoticeText(bare));
	}
}

public sealed class RunTrackTests
{
	[Fact]
	public void A_way_that_uses_a_street_twice_is_cut_at_the_right_pass()
	{
		(double, double) a = (51.05, 13.70), b = (51.05, 13.72), c = (51.06, 13.72), d = (51.04, 13.72);
		CoursePoint[] stops = [new(51.05, 13.70, null), new(51.06, 13.72, null), new(51.05, 13.72, null)];

		IReadOnlyList<(double Latitude, double Longitude)> way = RunTrack.Cut([a, b, c, b, d], stops)!;

		Assert.Equal(4, way.Count);
		Assert.Equal(51.06, way[2].Latitude, 5);
		Assert.Equal(51.05, way[^1].Latitude, 5);
	}
}
