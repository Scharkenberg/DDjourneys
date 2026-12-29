using System.Globalization;
using System.Text.Json;
using DDjourneys.Core.Tracking;

namespace DDjourneys.Tracking.Schutzengel;

internal sealed record TripStop(string Name, DateTimeOffset? Scheduled, DateTimeOffset? Realtime,
	string? Platform = null, bool PlatformIsTrack = false)
{
	public DateTimeOffset? Effective => Realtime ?? Scheduled;
}

internal sealed record TripEpisode(bool IsIndividual, string? MotName, string? Direction, TripStop From, TripStop To,
	IReadOnlyList<TripStop> Stops, TimeSpan? RequiredTime)
{
	/// <summary>
	/// The walking time a change really needs. A change without a footpath carries its whole
	/// planned wait as "duration"; that is no minimum, so it counts as zero.
	/// </summary>
	public TimeSpan MinimumTransfer
	{
		get
		{
			if (!IsIndividual || RequiredTime is not { } required) return TimeSpan.Zero;

			if (From.Scheduled is { } start
				&& To.Scheduled is { } end
				&& Math.Abs((end - start - required).TotalSeconds) <= 5)
			{
				return TimeSpan.Zero;
			}

			return required;
		}
	}
}

/// <summary>A change that is endangered (<see cref="Missed"/> false) or already lost.</summary>
internal sealed record ConnectionRisk(int EpisodeIndex, bool Missed, string Station);

/// <summary>
/// The walks the tracking service does not know: from where the traveller starts to the first stop, and from the last
/// stop to the destination. They come from the journey the traveller followed and are added to the timeline as
/// footpaths, so the journey starts when the walking starts and ends when the destination is reached.
/// </summary>
internal sealed record TripWalks(int LeadSeconds, string? From, int TrailSeconds, string? To)
{
	public bool IsEmpty => LeadSeconds <= 0 && TrailSeconds <= 0;
}

internal enum TripStage
{
	NotStarted,
	Riding,
	Changing,
	Arrived
}

internal sealed record TripSnapshot(TripStage Stage, TrackingPhase Phase, int EpisodeIndex,
	IReadOnlyList<int> SegmentLengths, IReadOnlyList<bool> SegmentIndividual, int Position, double Progress,
	string? MotName, string? Direction, string? CurrentStop, string? NextStop, DateTimeOffset? NextStopTime,
	string? Origin, string? Destination, DateTimeOffset? Start, DateTimeOffset? Arrival, TimeSpan Delay,
	ConnectionRisk? Risk)
{
	/// <summary>Where the current ride or walk ends (alighting stop for a ride).</summary>
	public TripStop? EpisodeEnd { get; init; }

	/// <summary>Progress position at the start of the current ride or walk (steady within it).</summary>
	public int EpisodeStartPosition { get; init; }

	/// <summary>The ride that follows the current walk, before the start the first one: line, boarding stop and time.</summary>
	public TripEpisode? NextRide { get; init; }

	/// <summary>Where the current ride or walk starts (with its real-time start).</summary>
	public TripStop? EpisodeStart { get; init; }

	/// <summary>Before the start: how far it is from the timetable, null without live data.</summary>
	public TimeSpan? StartDelay { get; init; }

	/// <summary>The current walk is the last part of the journey: on to the destination itself.</summary>
	public bool IsFinalWalk { get; init; }

	public static TripSnapshot Empty { get; } = new(TripStage.NotStarted, TrackingPhase.Planned, -1,
		[], [], 0, 0, null, null, null, null, null, null, null, null, null, TimeSpan.Zero, null);
}

/// <summary>
/// The service's view of a trip: ordered episodes (rides and footpaths) with planned and
/// real-time stop times. Progress is derived from the clock like the reference client does:
/// the current episode is the last one that has started, the stop before the first future stop
/// is the most recent one.
/// </summary>
internal sealed class TripTimeline
{
	private TripTimeline(int? dataVersion, IReadOnlyList<TripEpisode> episodes)
	{
		DataVersion = dataVersion;
		_core = episodes;
		Episodes = episodes;
	}

	/// <summary>The episodes as the service reports them (rides and the changes between them).</summary>
	private readonly IReadOnlyList<TripEpisode> _core;

	private TripWalks? _walks;

	/// <summary>
	/// Adds the walk to the first stop and the walk from the last stop as footpaths. Their times follow the vehicles
	/// (real time included): the first walk ends when the first vehicle leaves, the last starts when the last vehicle
	/// arrives. Safe to call again with the same walks; without any, the timeline is the service's own.
	/// </summary>
	public void SetWalks(TripWalks? walks)
	{
		if (Equals(_walks, walks)) return;

		_walks = walks;

		List<TripEpisode> episodes = [.. _core];

		if (walks is { IsEmpty: false } && episodes.Count > 0)
		{
			if (walks.LeadSeconds > 0 && !episodes[0].IsIndividual)
			{
				TripStop boarding = episodes[0].From;
				TimeSpan walk = TimeSpan.FromSeconds(walks.LeadSeconds);

				episodes.Insert(
					0,
					new TripEpisode(
						true, null, null,
						new TripStop(walks.From ?? boarding.Name, boarding.Scheduled - walk, boarding.Realtime - walk),
						boarding,
						(List<TripStop>)[],
						walk));
			}

			if (walks.TrailSeconds > 0 && !episodes[^1].IsIndividual)
			{
				TripStop alighting = episodes[^1].To;
				TimeSpan walk = TimeSpan.FromSeconds(walks.TrailSeconds);

				episodes.Add(
					new TripEpisode(
						true, null, null,
						alighting,
						new TripStop(walks.To ?? alighting.Name, alighting.Scheduled + walk, alighting.Realtime + walk),
						(List<TripStop>)[],
						walk));
			}
		}

		Episodes = episodes;
	}

	public int? DataVersion { get; }

	private static readonly TimeSpan Wavering = TimeSpan.FromMinutes(1);

	/// <summary>The ride last found under way.</summary>
	private int _ridden = -1;

	/// <summary>A new answer about the same trip goes on where the one before stood.</summary>
	public void GoOnFrom(TripTimeline? before) => _ridden = before?._ridden ?? -1;

	/// <summary>
	/// The last episode that has started, -1 before the first. A ride that has begun is not taken back for a delay that
	/// moves its departure less than a minute ahead.
	/// </summary>
	private int CurrentAt(DateTimeOffset now)
	{
		int current = -1;

		for (int i = 0; i <= LastReached; i++)
		{
			if (Episodes[i].From.Effective is { } start && start < (i == _ridden ? now + Wavering : now)) current = i;
		}

		return current;
	}

	/// <summary>
	/// The change at which the journey ends, because the next vehicle leaves before the one under way arrives; -1 when there
	/// is none. By less than a minute it may well have been caught: then the journey goes on once the vehicle has left.
	/// </summary>
	private int MissedChange()
	{
		for (int i = 1; i < Episodes.Count - 1; i++)
		{
			if (Episodes[i].IsIndividual && !Episodes[i - 1].IsIndividual && !Episodes[i + 1].IsIndividual
				&& Episodes[i + 1].From.Effective + Wavering <= Episodes[i - 1].To.Effective
				&& !IsEnsuredChange(i))
			{
				return i;
			}
		}

		return -1;
	}

	/// <summary>The last episode the traveller gets to: nobody boards a vehicle that left before they arrived.</summary>
	public int LastReached => MissedChange() is >= 0 and int missed ? missed : Episodes.Count - 1;

	/// <summary>Per change between consecutive rides: the provider ensures it (the next vehicle waits).</summary>
	private IReadOnlyList<bool> _ensured = [];

	/// <summary>Takes over the ensured changes of the plan's raw data; ignored when they do not fit the rides.</summary>
	public void SetEnsured(IReadOnlyList<bool>? ensured) => _ensured = ensured ?? [];

	private bool IsEnsuredChange(int episodeIndex)
	{
		int rides = Episodes.Count(episode => !episode.IsIndividual);

		if (_ensured.Count == 0 || _ensured.Count != rides - 1) return false;

		int before = Episodes.Take(episodeIndex).Count(episode => !episode.IsIndividual) - 1;

		return before >= 0 && before < _ensured.Count && _ensured[before];
	}

	/// <summary>
	/// True when a connection-risk text is about a change the provider ensures: it names the change's stop, or every
	/// change of the trip is ensured.
	/// </summary>
	public bool CoversEnsuredChange(string? text)
	{
		if (string.IsNullOrWhiteSpace(text)) return false;

		TripEpisode[] rides = [.. Episodes.Where(episode => !episode.IsIndividual)];

		if (rides.Length < 2 || _ensured.Count != rides.Length - 1) return false;

		if (_ensured.All(flag => flag)) return true;

		for (int i = 0; i < _ensured.Count; i++)
		{
			if (_ensured[i]
				&& rides[i].To.Name.Length > 0
				&& text.Contains(rides[i].To.Name, StringComparison.OrdinalIgnoreCase))
			{
				return true;
			}
		}

		return false;
	}

	public IReadOnlyList<TripEpisode> Episodes { get; private set; }

	public DateTimeOffset? Start => Episodes.Count == 0 ? null : Episodes[0].From.Effective;

	public DateTimeOffset? End => Episodes.Count == 0 ? null : Episodes[^1].To.Effective;

	/// <summary>
	/// Reads a <c>planRealtime</c> response, or the <c>journey</c> part of a plan that was posted.
	/// </summary>
	public static bool TryParse(JsonElement root, TripTimeline? previous, out TripTimeline timeline)
	{
		timeline = null!;

		if (root.ValueKind == JsonValueKind.Object
			&& !root.TryGetProperty("episodes", out _)
			&& root.TryGetProperty("journey", out JsonElement journey))
		{
			root = journey;
		}

		if (root.ValueKind != JsonValueKind.Object
			|| !root.TryGetProperty("episodes", out JsonElement episodesElement)
			|| episodesElement.ValueKind != JsonValueKind.Array)
		{
			return false;
		}

		List<TripEpisode> episodes = [];
		foreach (JsonElement element in episodesElement.EnumerateArray())
		{
			if (TryParseEpisode(element, out TripEpisode episode)) episodes.Add(episode);
		}

		if (episodes.Count == 0) return false;

		timeline =
			new TripTimeline(ReadInt(root, "data_version"), Normalize(episodes))
			{
				_ensured = previous?._ensured ?? []
			};
		return true;
	}

	public TripSnapshot Calculate(DateTimeOffset now)
	{
		if (Episodes.Count == 0) return TripSnapshot.Empty;

		int[] lengths = [.. Episodes.Select(SegmentLength)];
		bool[] individual = [.. Episodes.Select(episode => episode.IsIndividual)];
		int totalLength = lengths.Sum();

		DateTimeOffset? start = Start;
		DateTimeOffset? end = End;
		DateTimeOffset? plannedEnd = Episodes[^1].To.Scheduled ?? end;

		TimeSpan delay = end is { } actual && plannedEnd is { } planned ? actual - planned : TimeSpan.Zero;

		string origin = Episodes[0].From.Name;
		string destination = Episodes[^1].To.Name;

		TripSnapshot Build(TripStage stage, TrackingPhase phase, int episodeIndex, int position, string? mot,
			string? direction, TripStop? recent, TripStop? next, ConnectionRisk? risk) =>
			new(stage, phase, episodeIndex, lengths, individual, position, Math.Clamp((double)position / totalLength, 0, 1),
				mot, direction, recent?.Name, next?.Name, next?.Effective, origin, destination, start, end, delay, risk);

		if (end is { } finish && finish < now && MissedChange() < 0)
		{
			return Build(TripStage.Arrived, TrackingPhase.Arrived, Episodes.Count - 1, totalLength,
				Episodes[^1].MotName, Episodes[^1].Direction, Episodes[^1].To, null, null);
		}

		int current = CurrentAt(now);

		if (current < 0)
		{
			return Build(TripStage.NotStarted, TrackingPhase.Planned, -1, 0, Episodes[0].MotName, Episodes[0].Direction,
				null, Episodes[0].From, FindRisk(now)) with
			{
				NextRide = Episodes.FirstOrDefault(item => !item.IsIndividual),
				StartDelay = Episodes[0].From.Realtime - Episodes[0].From.Scheduled
			};
		}

		TripEpisode episode = Episodes[current];

		if (!episode.IsIndividual) _ridden = current;

		int episodeStartPosition = lengths.Take(current).Sum();
		int position = episodeStartPosition;

		if (episode.From.Effective is { } currentStart)
		{
			position += (int)Math.Clamp((now - currentStart).TotalSeconds, 0, lengths[current]);
		}

		TripStop recent;
		TripStop? next;

		if (episode.IsIndividual)
		{
			recent = episode.From;
			next = episode.To;
		}
		else
		{
			List<TripStop> timed =
				[.. episode.Stops.Where(stop => stop.Effective.HasValue).OrderBy(stop => stop.Effective)];

			int upcoming = timed.FindIndex(stop => stop.Effective > now);

			next = upcoming >= 0 ? timed[upcoming] : null;
			recent = upcoming > 0 ? timed[upcoming - 1] : upcoming == 0 ? episode.From : timed.Count > 0 ? timed[^1] : episode.To;
		}

		ConnectionRisk? risk = FindRisk(now);

		TripStage stage = episode.IsIndividual ? TripStage.Changing : TripStage.Riding;

		TrackingPhase phase =
			risk is not null ? TrackingPhase.AtRisk
				: episode.IsIndividual ? TrackingPhase.AtInterchange
				: TrackingPhase.InProgress;

		TripEpisode? nextRide =
			episode.IsIndividual
				? Episodes.Skip(current + 1).FirstOrDefault(item => !item.IsIndividual)
				: null;

		return Build(stage, phase, current, position, episode.MotName, episode.Direction, recent, next, risk) with
		{
			EpisodeEnd = episode.To,
			EpisodeStartPosition = episodeStartPosition,
			NextRide = nextRide,
			EpisodeStart = episode.From,
			IsFinalWalk = episode.IsIndividual && current == Episodes.Count - 1
		};
	}

	/// <summary>
	/// The whole course at <paramref name="now"/>: every episode with every stop and whether it is
	/// behind, current or ahead. Same clock rule as <see cref="Calculate"/>: the current episode is
	/// the last one that has started; in it, the next stop is the first one still in the future.
	/// </summary>
	public TrackedTrip Describe(DateTimeOffset now)
	{
		bool arrived = End is { } end && end < now && MissedChange() < 0;
		int current = CurrentAt(now);

		List<TrackedSegment> segments = [with(capacity: Episodes.Count)];

		for (int i = 0; i < Episodes.Count; i++)
		{
			TripEpisode episode = Episodes[i];

			bool passed = arrived || i < current;
			bool isCurrent = !arrived && i == current;

			IReadOnlyList<TripStop> source =
				episode.IsIndividual || episode.Stops.Count < 2
					? (List<TripStop>)[episode.From, episode.To]
					: episode.Stops;

			int next = -1;

			if (isCurrent)
			{
				for (int j = 0; j < source.Count; j++)
				{
					if (source[j].Effective is { } time && time > now)
					{
						next = j;
						break;
					}
				}
			}

			int recent = !isCurrent ? -1 : next < 0 ? source.Count - 1 : next - 1;

			List<TrackedStop> stops = [with(capacity: source.Count)];

			for (int j = 0; j < source.Count; j++)
			{
				TrackedStopState state =
					passed ? TrackedStopState.Passed
						: !isCurrent ? TrackedStopState.Upcoming
						: j == next ? TrackedStopState.Next
						: j == recent ? TrackedStopState.Current
						: next < 0 || j < next ? TrackedStopState.Passed
						: TrackedStopState.Upcoming;

				TripStop stop = source[j];

				stops.Add(new TrackedStop(stop.Name, stop.Scheduled, stop.Realtime, state, stop.Platform, stop.PlatformIsTrack));
			}

			segments.Add(
				new TrackedSegment(episode.IsIndividual, episode.MotName, episode.Direction, stops, passed,
					isCurrent, WalkTime(i)));
		}

		return new TrackedTrip(segments, now);
	}

	/// <summary>
	/// The walking time to show for an episode. A change between two rides may carry its whole planned wait as
	/// duration (a synthetic change, or a service answer without a footpath): only <see cref="TripEpisode.MinimumTransfer"/>
	/// is walking there, and none is known when it is zero. The walks at the ends of the journey are real walks.
	/// </summary>
	private TimeSpan? WalkTime(int index)
	{
		TripEpisode episode = Episodes[index];

		if (!episode.IsIndividual) return episode.RequiredTime;

		bool between =
			index > 0
			&& index < Episodes.Count - 1
			&& !Episodes[index - 1].IsIndividual
			&& !Episodes[index + 1].IsIndividual;

		if (!between) return episode.RequiredTime;

		TimeSpan walk = episode.MinimumTransfer;

		return walk > TimeSpan.Zero ? walk : null;
	}

	/// <summary>
	/// Where a new search starts when the journey breaks, and how many rides are done by then: the change at risk, else
	/// (it was missed by now, or a later ride is cancelled) where the ride or walk under way ends. No stop before the
	/// journey starts and in its last ride.
	/// </summary>
	public (string? Stop, int Rides) RecoveryPoint(TripSnapshot snapshot)
	{
		int at = snapshot.Risk?.EpisodeIndex ?? (snapshot.Stage is TripStage.Riding or TripStage.Changing ? snapshot.EpisodeIndex : -1);

		return at >= 0 && at < Episodes.Count && Episodes.Skip(at + 1).Any(episode => !episode.IsIndividual)
			? (Episodes[at].To.Name, Episodes.Take(at + 1).Count(episode => !episode.IsIndividual))
			: (snapshot.Risk?.Station, 0);
	}

	/// <summary>
	/// The earliest change between two rides that has not been left yet and cannot be made:
	/// the next vehicle leaves before the previous one arrives (missed), or earlier than the
	/// footpath allows (at risk). A missed one stays missed after that vehicle has left.
	/// </summary>
	private ConnectionRisk? FindRisk(DateTimeOffset now)
	{
		int missed = MissedChange();

		for (int i = 1; i < Episodes.Count - 1; i++)
		{
			TripEpisode change = Episodes[i];
			TripEpisode before = Episodes[i - 1];
			TripEpisode after = Episodes[i + 1];

			// An ensured connection waits for the arriving vehicle; it is neither at risk nor lost.
			if (IsEnsuredChange(i)) continue;

			if (!change.IsIndividual
				|| before.IsIndividual
				|| after.IsIndividual
				|| before.To.Effective is not { } arrival
				|| after.From.Effective is not { } departure
				|| (departure <= now && i != missed))
			{
				continue;
			}

			if (departure - arrival >= change.MinimumTransfer) continue;

			return new ConnectionRisk(i, departure < arrival, change.To.Name);
		}

		return null;
	}

	// ----- Parsing -----

	/// <summary>
	/// A vehicle that is late stays late: stops without a real-time value after a delayed stop of the same ride
	/// inherit that delay (the service often reports real time only for the stops near the vehicle).
	/// </summary>
	private static TripEpisode CarryDelay(TripEpisode episode)
	{
		if (episode.IsIndividual) return episode;

		TimeSpan? delay = null;

		static TimeSpan? DelayOf(TripStop stop) => stop.Realtime - stop.Scheduled;

		static TripStop Apply(TripStop stop, TimeSpan? late) =>
			stop.Realtime is null && stop.Scheduled is { } plan && late is { } by && by > TimeSpan.Zero
				? stop with { Realtime = plan + by }
				: stop;

		List<TripStop> stops = [with(capacity: episode.Stops.Count)];

		foreach (TripStop stop in episode.Stops)
		{
			delay = DelayOf(stop) ?? delay;
			stops.Add(Apply(stop, delay));
		}

		// The end inherits the delay picked up on the way; the origin's own counts only when no stop said anything.
		return episode with { To = Apply(episode.To, delay ?? DelayOf(episode.From)), Stops = stops };
	}

	private static List<TripEpisode> Normalize(List<TripEpisode> episodes)
	{
		for (int i = 0; i < episodes.Count; i++)
		{
			episodes[i] = CarryDelay(episodes[i]);
		}

		for (int i = 0; i < episodes.Count; i++)
		{
			TripEpisode episode = episodes[i];

			if (!episode.IsIndividual) continue;

			TripEpisode? previous = i > 0 ? episodes[i - 1] : null;
			TripEpisode? next = i < episodes.Count - 1 ? episodes[i + 1] : null;

			TripStop fromStop = episode.From;
			TripStop toStop = episode.To;

			if (previous is { IsIndividual: false } && next is { IsIndividual: false })
			{
				// A change between two rides: the vehicles carry the real-time values, the stop names
				// and the platforms (the footpath only knows planned times and may lack the platforms).
				fromStop = fromStop with
				{
					Name = previous.To.Name.Length > 0 ? previous.To.Name : fromStop.Name,
					Platform = previous.To.Platform ?? fromStop.Platform,
					PlatformIsTrack = previous.To.Platform is not null ? previous.To.PlatformIsTrack : fromStop.PlatformIsTrack,
					Scheduled = previous.To.Scheduled ?? fromStop.Scheduled,
					Realtime = previous.To.Realtime
				};

				toStop = toStop with
				{
					Name = next.From.Name.Length > 0 ? next.From.Name : toStop.Name,
					Platform = next.From.Platform ?? toStop.Platform,
					PlatformIsTrack = next.From.Platform is not null ? next.From.PlatformIsTrack : toStop.PlatformIsTrack,
					Scheduled = next.From.Scheduled ?? toStop.Scheduled,
					Realtime = next.From.Realtime
				};
			}
			else
			{
				if (fromStop.Effective is null && previous?.To.Effective is { } arrival)
				{
					fromStop = fromStop with { Scheduled = arrival };
				}

				if (toStop.Effective is null)
				{
					if (next?.From.Effective is { } departure)
					{
						toStop = toStop with { Scheduled = departure };
					}
					else if (fromStop.Effective is { } begin)
					{
						toStop = toStop with { Scheduled = begin + (episode.RequiredTime ?? TimeSpan.Zero) };
					}
				}
			}

			episodes[i] = episode with
			{
				From = fromStop,
				To = toStop,
				Stops = (List<TripStop>)[fromStop, toStop]
			};
		}

		return episodes;
	}

	private static int SegmentLength(TripEpisode episode)
	{
		TimeSpan duration =
			episode.From.Effective is { } start && episode.To.Effective is { } end && end > start
				? end - start
				: episode.RequiredTime ?? TimeSpan.FromMinutes(1);

		return Math.Max(30, (int)Math.Round(duration.TotalSeconds));
	}

	private static bool TryParseEpisode(JsonElement element, out TripEpisode episode)
	{
		episode = null!;

		if (element.ValueKind != JsonValueKind.Object) return false;

		bool individual = string.Equals(SchutzengelPlanList.ReadString(element, "type"), "individual",
			StringComparison.OrdinalIgnoreCase);

		string? motName = null;
		string? direction = null;

		if (element.TryGetProperty("mot", out JsonElement mot) && mot.ValueKind == JsonValueKind.Object)
		{
			motName = SchutzengelPlanList.ReadString(mot, "name");
			direction = SchutzengelPlanList.ReadString(mot, "direction");
		}

		List<TripStop> stops = [];

		if (element.TryGetProperty("allStations", out JsonElement all) && all.ValueKind == JsonValueKind.Array)
		{
			foreach (JsonElement item in all.EnumerateArray())
			{
				if (TryParseStop(item, out TripStop stop))
				{
					stops.Add(stop);
				}
			}
		}

		TripStop? fromStop = TryParseStop(element, "from");
		TripStop? toStop = TryParseStop(element, "to");

		if (stops.Count == 0)
		{
			if (fromStop is not null)
			{
				stops.Add(fromStop);
			}

			if (toStop is not null && (stops.Count == 0 || toStop != stops[^1]))
			{
				stops.Add(toStop);
			}
		}

		fromStop ??= stops.FirstOrDefault();
		toStop ??= stops.LastOrDefault();

		if (fromStop is null || toStop is null) return false;

		TimeSpan? required = null;

		if (ReadDouble(element, "durationSeconds") is { } seconds && seconds >= 0)
		{
			required = TimeSpan.FromSeconds(seconds);
		}
		else if (ReadDouble(element, "requiredTimeMS") is { } milliseconds && milliseconds >= 0)
		{
			required = TimeSpan.FromMilliseconds(milliseconds);
		}

		episode = new TripEpisode(individual, motName, direction, fromStop, toStop, stops, required);

		return true;
	}

	private static TripStop? TryParseStop(JsonElement parent, string name) =>
		parent.TryGetProperty(name, out JsonElement stop) && TryParseStop(stop, out TripStop parsed)
			? parsed
			: null;

	private static bool TryParseStop(JsonElement element, out TripStop stop)
	{
		stop = null!;

		if (element.ValueKind != JsonValueKind.Object) return false;

		element.TryGetProperty("scheduledTime", out JsonElement scheduled);
		element.TryGetProperty("realtime", out JsonElement realtime);

		(string? platform, bool isTrack) = ReadPlatform(element);

		stop = new TripStop(SchutzengelPlanList.ReadString(element, "name") ?? string.Empty,
			SchutzengelTime.Read(scheduled), SchutzengelTime.Read(realtime), platform, isTrack);

		return true;
	}

	/// <summary>
	/// The platform of a stop: an object {type, name} ("Steig" = platform, "Gleis"/"Railtrack" = track,
	/// or the numeric wire code 2 for a track) or, leniently, a plain string.
	/// </summary>
	private static (string? Name, bool IsTrack) ReadPlatform(JsonElement stop)
	{
		if (!stop.TryGetProperty("platform", out JsonElement platform)) return (null, false);

		if (platform.ValueKind == JsonValueKind.String) return (Clean(platform.GetString()), false);

		if (platform.ValueKind != JsonValueKind.Object) return (null, false);

		string? name = Clean(SchutzengelPlanList.ReadString(platform, "name"));
		bool isTrack = false;

		if (platform.TryGetProperty("type", out JsonElement type))
		{
			isTrack =
				type.ValueKind == JsonValueKind.Number
					? type.TryGetInt32(out int code) && code == SchutzengelWireCodes.PlatformTypeRailtrack
					: type.ValueKind == JsonValueKind.String
						&& type.GetString() is { } text
						&& (text.Contains("gleis", StringComparison.OrdinalIgnoreCase)
							|| text.Contains("rail", StringComparison.OrdinalIgnoreCase)
							|| text.Contains("track", StringComparison.OrdinalIgnoreCase));
		}

		return (name, isTrack);
	}

	private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

	// ----- JSON helpers -----

	private static double? ReadDouble(JsonElement element, string name)
	{
		if (!element.TryGetProperty(name, out JsonElement value)) return null;

		if (value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out double number)) return number;

		if (value.ValueKind == JsonValueKind.String
			&& double.TryParse(value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture,
				out double parsed))
		{
			return parsed;
		}

		return null;
	}

	private static int? ReadInt(JsonElement element, string name)
	{
		if (!element.TryGetProperty(name, out JsonElement value)) return null;

		if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int number)) return number;

		if (value.ValueKind == JsonValueKind.String
			&& int.TryParse(value.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed))
		{
			return parsed;
		}

		return null;
	}
}