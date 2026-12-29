using System.Globalization;
using DDjourneys.Core.Tracking;
using DDjourneys.Core.Tracking.Live;
using DDjourneys.Localization;
using DDjourneys.Support;

namespace DDjourneys.Tracking.Schutzengel;

/// <summary>
/// Turns a trip snapshot into the platform-neutral <see cref="LiveJourneyContent"/>. Every
/// <see cref="ILiveJourneySurface"/> renders the same content, so wording and countdown logic
/// live here once.
/// </summary>
internal static class SchutzengelLiveContent
{
	/// <summary>
	/// What the notification says is what the traveller has to DO next: board, get off, change, walk. It therefore
	/// only changes when that changes (new ride or walk, a different time or platform, a delay, a notice, a risk),
	/// never with the passing of intermediate stops. Countdowns run natively via <c>When</c> and need no updates.
	/// The optional <paramref name="disruptionLine"/> (B4, the auto-watch of W1-B4b) is appended as a second
	/// line while the journey is still going. No line that counts stops or minutes: it changed the content at
	/// every stop and every minute, and each change is a notification update.
	/// <paramref name="asOf"/>: the last answer of the service, when it is old enough to be worth saying.
	/// </summary>
	public static LiveJourneyContent Create(string planId, TripSnapshot snapshot, TrackingPhase phase,
		string? notice, DateTimeOffset now, TrackingStrings strings, string? disruptionLine = null, DateTimeOffset? asOf = null)
	{
		ArgumentNullException.ThrowIfNull(snapshot);
		ArgumentNullException.ThrowIfNull(strings);

		string origin = snapshot.Origin ?? string.Empty;
		string destination = snapshot.Destination ?? string.Empty;
		string route = string.Format(CultureInfo.CurrentCulture, strings.NotifRoute, origin, destination);

		// How late the journey ends, said with its time: a bare "+1 min" read as the delay of the next vehicle.
		string? delay =
			snapshot.Delay >= TimeSpan.FromMinutes(1) && snapshot.Arrival is { } arrival
				? string.Format(CultureInfo.CurrentCulture, strings.NotifArrive, $"{Format.Time(arrival)} {Format.Delay(snapshot.Delay)}")
				: null;

		string title;
		string text;
		string? shortText = null;
		bool ongoing = true;
		DateTimeOffset? when = null;
		int position = snapshot.Position;
		DateTimeOffset? positionAt = null;

		switch (phase)
		{
			case TrackingPhase.Arrived:
				title = strings.NotifArrivedTitle;
				text = destination.Length > 0 ? destination : route;
				ongoing = false;
				break;

			case TrackingPhase.Cancelled:
				title = strings.NotifCancelledTitle;
				text = string.IsNullOrWhiteSpace(notice) ? route : notice;
				ongoing = false;
				break;

			case TrackingPhase.AtRisk:
				title = strings.PhaseAtRisk;
				text =
					snapshot.Risk is { } risk
						? string.Format(CultureInfo.CurrentCulture,
							risk.Missed ? strings.NotifMissedText : strings.NotifTightText, risk.Station)
						: string.IsNullOrWhiteSpace(notice) ? route : notice;
				shortText = "!";
				position = snapshot.EpisodeStartPosition;
				positionAt = now - TimeSpan.FromSeconds(Math.Max(0, snapshot.Position - snapshot.EpisodeStartPosition));
				break;

			case TrackingPhase.AtInterchange:
			{
				TripEpisode? ride = snapshot.NextRide;
				string here = snapshot.CurrentStop ?? snapshot.NextStop ?? origin;
				string? there = ride?.From.Name;

				// The walk after the last ride goes to the destination itself, and the journey ends with it.
				string? goal = snapshot.IsFinalWalk ? destination : there;

				// A real walk to another stop is named as such; a change at the same stop is just "change".
				bool walks =
					snapshot.IsFinalWalk
					|| snapshot.EpisodeIndex == 0
					|| (there is { Length: > 0 } && !string.Equals(there.Trim(), here.Trim(), StringComparison.OrdinalIgnoreCase));

				title =
					walks && goal is { Length: > 0 }
						? string.Format(CultureInfo.CurrentCulture, strings.CourseWalk, goal)
						: string.Format(CultureInfo.CurrentCulture, strings.NotifChangeTitle, here);

				// Walks say from when until when; a walk to a ride adds where and when to board.
				string? walkTimes =
					walks && snapshot.EpisodeStart is { } walkStart && snapshot.EpisodeEnd is { } walkEnd
						? string.Format(CultureInfo.CurrentCulture, strings.NotifWalkFromUntil,
							Format.TimeOrDash(walkStart.Effective), Format.TimeOrDash(walkEnd.Effective))
						: null;

				text =
					ride is not null
						? walkTimes is null
							? Boarding(ride, strings)
							: $"{walkTimes}. {Boarding(ride, strings)}"
						: walkTimes
							?? string.Format(CultureInfo.CurrentCulture, strings.NotifChangeText, Format.TimeOrDash(snapshot.NextStopTime));
				when =
					snapshot.IsFinalWalk
						? snapshot.EpisodeEnd?.Effective
						: ride?.From.Effective ?? snapshot.NextStopTime;
				// The status chip of a live update: where to board next, when the service names a platform.
				shortText =
					ride is { From.Platform: { Length: > 0 } platform }
						? string.Format(CultureInfo.CurrentCulture,
							ride.From.PlatformIsTrack ? strings.CourseTrack : strings.CoursePlatform,
							platform)
						: null;
				position = snapshot.EpisodeStartPosition;
				positionAt = now - TimeSpan.FromSeconds(Math.Max(0, snapshot.Position - snapshot.EpisodeStartPosition));
				break;
			}

			case TrackingPhase.InProgress:
				title =
					snapshot.MotName is { Length: > 0 } line
						&& snapshot.Direction is { Length: > 0 } direction
						? string.Format(CultureInfo.CurrentCulture, strings.NotifRiding, line, direction)
						: route;
				text =
					snapshot.EpisodeEnd is { Name.Length: > 0 } end
						? string.Format(CultureInfo.CurrentCulture, strings.NotifGetOff,
							WithPlatform(end.Name, end.Platform, end.PlatformIsTrack, strings),
							TimeOf(end))
						: route;
				when = snapshot.EpisodeEnd?.Effective;
				position = snapshot.EpisodeStartPosition;
				positionAt = now - TimeSpan.FromSeconds(Math.Max(0, snapshot.Position - snapshot.EpisodeStartPosition));
				break;

			default:
				title = string.Format(CultureInfo.CurrentCulture, strings.NotifStartsAt,
					$"{Format.TimeOrDash(snapshot.Start)} {Format.Delay(snapshot.StartDelay)}".TrimEnd());
				text = FirstStep(snapshot, strings) is { } step ? $"{step}\n{route}" : route;
				// How late the journey ends says nothing yet; beside the start it read as the start's delay.
				delay = null;
				when = snapshot.Start;
				break;
		}

		// B4: the auto-watch's line, one extra line while the journey is still going (the ended states say
		// their own last word).
		if (disruptionLine is { Length: > 0 }
			&& phase is not TrackingPhase.Arrived
			&& phase is not TrackingPhase.Cancelled)
		{
			text = $"{text}\n{disruptionLine}";
		}

		if (asOf is { } answered)
		{
			string age = string.Format(CultureInfo.CurrentCulture, strings.AsOf, Format.Time(answered));

			delay = delay is null ? age : $"{age} \u00b7 {delay}";
		}

		int[] segments = [.. snapshot.SegmentLengths.Select(length => Math.Max(1, length))];
		int total = segments.Sum();

		return new LiveJourneyContent(planId, title, text, delay, shortText, segments,
			snapshot.SegmentIndividual, Math.Clamp(position, 0, total), phase, ongoing, when, positionAt);
	}

	/// <summary>The start alert: when to go, the first step and the whole way with the walks at its ends.</summary>
	public static JourneyAlert StartAlert(string planId, TripSnapshot snapshot, SchutzengelRawSummary? summary,
		DateTimeOffset? start, TrackingStrings strings)
	{
		string route = string.Format(CultureInfo.CurrentCulture, strings.NotifRoute,
			snapshot.Origin ?? summary?.Origin, snapshot.Destination ?? summary?.Destination);

		return new JourneyAlert(planId, JourneyAlertKind.Start, $"{strings.NotifStartAlertTitle} \u00b7 {Format.TimeOrDash(start)}",
			FirstStep(snapshot, strings) is { } step ? $"{step}\n{route}" : route);
	}

	/// <summary>What to do first, known before the start: the walk, if there is one, and the ride to board.</summary>
	private static string? FirstStep(TripSnapshot snapshot, TrackingStrings strings)
	{
		if (snapshot is not { Stage: TripStage.NotStarted, NextRide: { } ride }) return null;

		return snapshot.SegmentIndividual is [true, ..]
			? $"{string.Format(CultureInfo.CurrentCulture, strings.CourseWalk, ride.From.Name)}. {Boarding(ride, strings)}"
			: Boarding(ride, strings);
	}

	/// <summary>Where to get off, and the ride to change to: with the app asleep this alert is all that guides through a change.</summary>
	public static string GetOffText(IReadOnlyList<TripEpisode> episodes, int index, TripStop end, TrackingStrings strings)
	{
		string text = string.Format(CultureInfo.CurrentCulture, strings.NotifGetOff, end.Name, Format.TimeOrDash(end.Effective));

		return episodes.Skip(index + 1).FirstOrDefault(item => !item.IsIndividual) is { } ride ? $"{text}\n{Boarding(ride, strings)}" : text;
	}

	/// <summary>Content for the service notification while journeys wait for their start.</summary>
	public static LiveJourneyContent Waiting(WatchedJourney journey, TrackingStrings strings)
	{
		ArgumentNullException.ThrowIfNull(strings);

		return new LiveJourneyContent(
			journey.PlanId,
			string.Format(CultureInfo.CurrentCulture, strings.NotifStartsAt,
				Format.TimeOrDash(journey.Departure)),
			string.Format(CultureInfo.CurrentCulture, strings.NotifRoute, journey.Origin,
				journey.Destination),
			null,
			null,
			[],
			[],
			0,
			TrackingPhase.Planned,
			true,
			journey.Departure);
	}

	/// <summary>Content for a paused journey: it is not monitored; the surface offers to resume it.</summary>
	public static LiveJourneyContent Paused(WatchedJourney journey, TrackingStrings strings)
	{
		ArgumentNullException.ThrowIfNull(strings);

		return new LiveJourneyContent(
			journey.PlanId,
			strings.SectionPaused,
			string.Format(CultureInfo.CurrentCulture, strings.NotifRoute, journey.Origin,
				journey.Destination),
			journey.Departure is { } departure
				? string.Format(CultureInfo.CurrentCulture, strings.NotifStartsAt, Format.TimeOrDash(departure))
				: null,
			null,
			[],
			[],
			0,
			TrackingPhase.Paused,
			false);
	}

	public static LiveJourneyContent Monitoring(TrackingStrings strings) => new(string.Empty,
		strings.NotifMonitoring, string.Empty, null, null, [], [], 0, TrackingPhase.Planned, true);

	private static string Boarding(TripEpisode ride, TrackingStrings strings)
	{
		string line =
			ride.MotName is not { Length: > 0 } name ? ride.From.Name
				: ride.Direction is { Length: > 0 } direction ? $"{name} \u2192 {direction}" : name;

		return string.Format(CultureInfo.CurrentCulture, strings.NotifBoard,
			WithPlatform(line, ride.From.Platform, ride.From.PlatformIsTrack, strings),
			TimeOf(ride.From));
	}

	/// <summary>"15:13 (+1)": the note is the vehicle's own delay at this stop, and stands there only when it is late.</summary>
	private static string TimeOf(TripStop stop) =>
		stop.Realtime - stop.Scheduled is { } late && late >= TimeSpan.FromMinutes(1)
			? $"{Format.TimeOrDash(stop.Effective)} {Format.Delay(late)}"
			: Format.TimeOrDash(stop.Effective);

	private static string WithPlatform(string text, string? platform, bool isTrack, TrackingStrings strings) =>
		string.IsNullOrWhiteSpace(platform)
			? text
			: $"{text}, {string.Format(CultureInfo.CurrentCulture, isTrack ? strings.CourseTrack : strings.CoursePlatform, platform)}";
}
