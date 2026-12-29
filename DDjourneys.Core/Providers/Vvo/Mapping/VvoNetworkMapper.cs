using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using DDjourneys.Core.Models;
using DDjourneys.Core.Providers.Vvo.Models;
using DDjourneys.Core.Services;

namespace DDjourneys.Core.Providers.Vvo.Mapping;

/// <summary>Maps the departure monitor, route change, line and map DTOs of the VVO WebAPI to the app's models.</summary>
public static partial class VvoNetworkMapper
{
	public static DepartureBoard MapBoard(VvoDepartureResponse response, Location stop, bool isArrival)
	{
		string stopId = stop.Id ?? string.Empty;

		return new DepartureBoard
		{
			StopName = response.Name ?? stop.Name,
			StopPlace = VvoPlaces.Resolve(response.Place ?? stop.Place),
			Departures =
				[.. response.Departures.Select(departure => MapDeparture(departure, stopId, isArrival))
					.OfType<Departure>()]
		};
	}

	public static Departure? MapDeparture(VvoDeparture departure, string stopId, bool isArrival)
	{
		DateTimeOffset? scheduled = departure.ScheduledTime ?? departure.RealTime;

		if (scheduled is not { } plan || string.IsNullOrWhiteSpace(departure.Id)) return null;

		return new Departure
		{
			Id = departure.Id,
			StopId = stopId,
			IsArrival = isArrival,
			Line =
				new TransitLine
				{
					Name = departure.LineName ?? string.Empty,
					Mode = ModeOf(departure.Mot, departure.LineName),
					Destination = departure.Direction?.Trim(),
					DirectionId = departure.DlId
				},
			Scheduled = plan,
			Realtime = departure.RealTime,
			Platform = departure.Platform?.Name,
			PlatformKind = StopLabel.KindOf(departure.Platform?.Type),
			State = StateOf(departure.State),
			Occupancy = VvoModeMapper.MapOccupancy(departure.Occupancy),
			RouteChangeIds = [.. departure.RouteChanges.Where(id => !string.IsNullOrWhiteSpace(id))]
		};
	}

	public static IReadOnlyList<RunStop> MapRun(VvoRunResponse response) =>
		[.. response.Stops.Where(stop => !string.IsNullOrWhiteSpace(stop.Name))
			.Select(
				stop =>
				{
					(double Latitude, double Longitude)? position = Position(stop.Latitude, stop.Longitude);

					return new RunStop
					{
						Station =
							new Station
							{
								Id = stop.Id ?? string.Empty,
								ProviderId = VvoProviderInfo.Id,
								Name = stop.Name ?? string.Empty,
								Place = VvoPlaces.OfRunStop(stop.Place, stop.Name),
								Latitude = position?.Latitude,
								Longitude = position?.Longitude,
								Platform = stop.Platform?.Name,
								PlatformKind = StopLabel.KindOf(stop.Platform?.Type)
							},
						Position = RunPositionOf(stop.Position),
						Scheduled = stop.Time,
						Realtime = stop.RealTime,
						State = StateOf(stop.State),
						Occupancy = VvoModeMapper.MapOccupancy(stop.Occupancy)
					};
				})];

	/// <param name="planned">When given: the ids of the changes that are not short-term (else the Type field decides).</param>
	public static DisruptionReport MapDisruptions(VvoRouteChangesResponse response,
		IReadOnlySet<string>? planned = null)
	{
		Dictionary<string, DisruptionLine> lines =
			response.Lines.Select(MapLine).OfType<DisruptionLine>().GroupBy(line => line.Id)
				.ToDictionary(group => group.Key, group => group.First());

		// A notice that names a line in its title ("Streckenstörung RB33") is a disruption of that line: as a general
		// notice the line filter, the watched lines and their badge would never see it.
		ILookup<bool, (VvoBanner Banner, IReadOnlyList<DisruptionLine> Lines)> notices =
			response.Banners.Where(banner => !string.IsNullOrWhiteSpace(banner.Title))
				.Select(banner => (Banner: banner, Lines: LinesNamed(PlainText(banner.Title), lines.Values)))
				.ToLookup(notice => notice.Lines.Count > 0);

		return new DisruptionReport
		{
			Changes =
				[.. notices[true].Select(notice => new Disruption
					{
						Id = $"notice:{PlainText(notice.Banner.Title)}",
						Title = PlainText(notice.Banner.Title),
						Description = PlainText(notice.Banner.Description),
						DescriptionHtml = notice.Banner.Description ?? string.Empty,
						Published = notice.Banner.ModifiedTime,
						Lines = notice.Lines
					}),
				.. response.Changes.Where(change => !string.IsNullOrWhiteSpace(change.Id))
					.Select(
						change =>
							new Disruption
							{
								Id = change.Id!,
								Title = PlainText(change.Title),
								Description = PlainText(change.Description),
								DescriptionHtml = change.Description ?? string.Empty,
								IsPlanned = planned?.Contains(change.Id!) ?? string.Equals(change.Type, "Scheduled", StringComparison.OrdinalIgnoreCase),
								AffectsRouting = change.TripRequestInclude,
								Published = change.PublishDate,
								Lines =
									[.. change.LineIds.Select(id => lines.GetValueOrDefault(id))
										.OfType<DisruptionLine>()],
								Periods =
									[.. change.ValidityPeriods
										.Select(
											period =>
												new DisruptionPeriod
												{
													Begin = period.Begin,
													End = period.End
												})]
							})],
			Banners =
				[.. notices[false].Select(notice => new NetworkBanner
					{
						Title = PlainText(notice.Banner.Title),
						Description = PlainText(notice.Banner.Description),
						DescriptionHtml = notice.Banner.Description ?? string.Empty,
						Modified = notice.Banner.ModifiedTime
					})]
		};
	}

	/// <summary>
	/// The lines a title names: train lines by their prefix ("RB33", "S 1"), numbers only behind the word "Linie(n)".
	/// The text below a title is not read: it names the lines to take instead.
	/// </summary>
	private static IReadOnlyList<DisruptionLine> LinesNamed(string title, IEnumerable<DisruptionLine> known)
	{
		IEnumerable<string> names =
			LineWithPrefix().Matches(title).Select(match => match.Value)
				.Concat(NumberedLines().Matches(title).SelectMany(match => LineNumber().Matches(match.Value).Select(number => number.Value)));

		return
			[.. names.Select(name => name.Replace(" ", string.Empty, StringComparison.Ordinal))
				.Distinct(StringComparer.OrdinalIgnoreCase)
				.Select(name => known.FirstOrDefault(line => LineCourseService.SameLine(line.Name, name)) ?? (IsRoad(name) ? null
					: new DisruptionLine { Id = $"name:{name}", Name = name, Mode = ModeGuess.OfLine(name) }))
				.OfType<DisruptionLine>()];
	}

	/// <summary>"S 81" is a state road unless the VVO knows such a line; the S-Bahn here has one digit.</summary>
	private static bool IsRoad(string name) => name.Length > 2 && name[0] is 'S' or 's' && char.IsAsciiDigit(name[1]);

	[GeneratedRegex(@"\b(?:RB|RE|TL|S|U) ?\d{1,2}\b", RegexOptions.CultureInvariant)]
	private static partial Regex LineWithPrefix();

	[GeneratedRegex(@"\bLinien?\s+\d{1,3}\b(?:(?:\s*[,/+]\s*|\s+und\s+)\d{1,3}\b)*", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
	private static partial Regex NumberedLines();

	[GeneratedRegex(@"\d{1,3}")]
	private static partial Regex LineNumber();

	public static DisruptionLine? MapLine(VvoChangedLine line)
	{
		if (string.IsNullOrWhiteSpace(line.Id) || string.IsNullOrWhiteSpace(line.Name)) return null;

		return new DisruptionLine
		{
			Id = line.Id,
			Name = line.Name,
			Mode = ModeOf(line.Mot, line.Name),
			Operator = line.TransportationCompany
		};
	}

	public static IReadOnlyList<StopLine> MapStopLines(VvoStopLinesResponse response) =>
		[.. response.Lines.Where(line => !string.IsNullOrWhiteSpace(line.Name))
			.Select(
				line =>
					new StopLine
					{
						Name = line.Name!,
						Mode = ModeOf(line.Mot, line.Name),
						RouteChangeIds = [.. line.Changes],
						Directions =
							[.. line.Directions.Where(direction => !string.IsNullOrWhiteSpace(direction.Name))
								.Select(
									direction =>
										new StopLineDirection
										{
											Name = direction.Name!.Trim(),
											Timetables =
												[.. direction.TimeTables.Select(table => table.Name)
													.Where(name => !string.IsNullOrWhiteSpace(name))
													.Select(name => name!)]
										})]
					})];

	/// <summary>The name only tells the kind of train; every other mode comes from the type alone.</summary>
	public static TransitMode ModeOf(string? mot, string? name) =>
		VvoModeMapper.MapMode(new VvoMot { Type = mot }) is var mode && mode == TransitMode.RegionalTrain && ModeGuess.IsLongDistance(name)
			? TransitMode.LongDistanceTrain
			: mode;

	public static DepartureState StateOf(string? state) =>
		state?.Trim().ToLowerInvariant() switch
		{
			"intime" => DepartureState.InTime,
			"delayed" => DepartureState.Delayed,
			"cancelled" => DepartureState.Cancelled,
			_ => DepartureState.Unknown
		};

	private static RunPosition RunPositionOf(string? position) =>
		position?.Trim().ToLowerInvariant() switch
		{
			"previous" => RunPosition.Previous,
			"current" => RunPosition.Current,
			"next" => RunPosition.Next,
			"onward" => RunPosition.Onward,
			_ => RunPosition.Unknown
		};

	/// <summary>A GK4 pair as the API names it (first "latitude", second "longitude") to WGS84.</summary>
	public static (double Latitude, double Longitude)? Position(double first, double second) =>
		VvoCoordinateConverter.TryFromPointFields(first.ToString("F0", CultureInfo.InvariantCulture),
			second.ToString("F0", CultureInfo.InvariantCulture),
			out (double Latitude, double Longitude) result) ? result : null;

	/// <summary>The provider sends HTML in titles and descriptions; the app shows text.</summary>
	public static string PlainText(string? html)
	{
		if (string.IsNullOrWhiteSpace(html)) return string.Empty;

		string text = LineBreaksRx().Replace(html, "\n");

		text = TagsRx().Replace(text, string.Empty);
		text = WebUtility.HtmlDecode(text);
		text = text.Replace(' ', ' ');
		text = SpacesRx().Replace(text, " ");
		text = NewlineSpacesRx().Replace(text, "\n");
		text = BlankLinesRx().Replace(text, "\n\n");

		return text.Trim();
	}

	[GeneratedRegex(@"<\s*(br\s*/?|/p|/div|/li|/h\d)\s*>", RegexOptions.IgnoreCase)]
	private static partial Regex LineBreaksRx();

	[GeneratedRegex(@"<[^>]+>")]
	private static partial Regex TagsRx();

	[GeneratedRegex(@"[ \t\r\f\v]+")]
	private static partial Regex SpacesRx();

	[GeneratedRegex(@" *\n *")]
	private static partial Regex NewlineSpacesRx();

	[GeneratedRegex(@"\n{3,}")]
	private static partial Regex BlankLinesRx();
}
