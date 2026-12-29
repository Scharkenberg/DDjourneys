using DDjourneys.Core.Models;
using DDjourneys.Core.Services;
using DDjourneys.Localization;

namespace DDjourneys.Support;

/// <summary>
/// One row of the journey timeline. Rails are drawn per row: RailTop is the
/// line above a stop's node, RailBottom the line below it (and the full-height
/// line for rows that have no node).
/// </summary>
public closed class TimelineRow : ObservableObject
{
	public Color RailTop { get; init; } = Colors.Transparent;

	public Color RailBottom { get; init; } = Colors.Transparent;

	/// <summary>The rail of a walk (or the bike feeder) is dotted, a vehicle's is a line.</summary>
	public bool TopOnFoot => TimelineRowFactory.IsOnFoot(RailTop);

	public bool BottomOnFoot => TimelineRowFactory.IsOnFoot(RailBottom);

	public string Description { get; set => SetProperty(ref field, value); } = string.Empty;
}

/// <summary>A row with a walk whose way can be unfolded: a walk of its own, or the one inside a change.</summary>
public closed class WalkPathRow : TimelineRow
{
	/// <summary>The ends of the walk; null when there is no way to describe.</summary>
	public Station? From { get; init; }

	public Station? To { get; init; }

	/// <summary>The compass direction of the vehicle one gets off here: what the walk's first step is told by. Null without one.</summary>
	public double? Travel { get; init; }

	/// <summary>The platforms at both ends ("Pl. 3"), where they are known: the walk's map tells one stop's platforms apart.</summary>
	public string? FromPlatform { get; init; }

	public string? ToPlatform { get; init; }

	/// <summary>When one gets off here, and the ride after the change; null where there is none, or it waits.</summary>
	public DateTimeOffset? Arrives { get; init; }

	public JourneyLeg? RideAfter { get; init; }

	/// <summary>How long the walk takes, as far as it is known.</summary>
	public TimeSpan? Walk { get; set; }

	public bool CanSwapRide { get; set; }

	/// <summary>
	/// The ride after the change cannot be reached: the row offers the next one that can be. Decided when the row is built,
	/// so that the line pushes nothing down later; only a walk that turns out longer than its estimate adds it afterwards.
	/// </summary>
	public bool IsMissed { get; set => SetProperty(ref field, value, [nameof(HasNextRide)]); }

	public bool HasNextRide => CanSwapRide && IsMissed && RideAfter is not null;

	public string NextRideText => string.Format(System.Globalization.CultureInfo.CurrentCulture,
		LocalizationService.Current.CurrentStrings.Journey.NextRide, RideAfter?.Line?.Name).TrimEnd();

	/// <summary>The journey view model whose commands the row's buttons run (bound directly: no ancestor lookup per row).</summary>
	public DDjourneys.Pages.JourneyViewModel? Owner { get; set; }

	/// <summary>Both ends are on the map, so the way between them can be described.</summary>
	public bool HasDirections => From is { Latitude: not null, Longitude: not null } && To is { Latitude: not null, Longitude: not null };

	public bool IsExpanded { get; set => SetProperty(ref field, value, [nameof(ChevronRotation)]); }

	public double ChevronRotation => IsExpanded ? 180 : 0;

	public IReadOnlyList<WalkStepRow> Steps { get; private set => SetProperty(ref field, value, [nameof(HasSteps)]); } = [];

	public bool HasSteps => Steps.Count > 0;

	/// <summary>Loading, nothing found or failed; null once the steps are there.</summary>
	public string? StepsStatus { get; set => SetProperty(ref field, value, [nameof(HasStepsStatus)]); }

	public bool HasStepsStatus => StepsStatus is not null;

	/// <summary>The way as it was found: its steps, and its length (and time) on the walk's chip.</summary>
	/// <param name="fromHouse">The walk starts at an address: its first step is told from the door.</param>
	public void Show(WalkPath path, bool fromHouse, IUiStrings strings)
	{
		if (HasSteps) return;

		List<WalkStepRow> steps = path.Steps.Count > 0 ? [WalkStepRow.First(path, Travel, fromHouse ? null : From?.Name, WordOf(FromPlatform), strings)] : [];

		for (int i = 1; i < path.Steps.Count; i++)
		{
			WalkStep step = path.Steps[i];
			WalkStep before = path.Steps[i - 1];

			// Right after the stop, a "street" named like it is its platform: nothing to cross by name.
			if (i == 1 && step.Way == WalkWay.Crossing && !fromHouse && step.IsNamedLike(From?.Name)) step = step with { Name = string.Empty };

			// The second half of the same crossing.
			if (step.Way == WalkWay.Crossing && before.Way == WalkWay.Crossing && step.Name == before.Name) step = step with { Name = string.Empty };

			steps.Add(WalkStepRow.Of(step, again: step.Way == before.Way && step.Name == before.Name, WordOf(ToPlatform), strings));
		}

		// Where it ends: the platform one looks for (unless the last step is that very track), else "goal", and its side.
		bool isThere = path.Steps is [.., { Way: WalkWay.Track } last] && ToPlatform == $"{WordOf(ToPlatform)} {last.Name}";
		string? goal = path.Goal switch
		{
			WalkStart.Left => Say(strings.Journey.GoalLeft, ToPlatform ?? strings.Journey.Goal),
			WalkStart.Right => Say(strings.Journey.GoalRight, ToPlatform ?? strings.Journey.Goal),
			_ => ToPlatform is null || isThere ? null : Say(strings.Journey.GoalAhead, ToPlatform)
		};

		if (steps.Count > 0 && goal is not null)
		{
			steps[^1] = steps[^1] with { Text = $"{steps[^1].Text} \u00b7\u00a0{goal}", Description = $"{steps[^1].Description}, {goal}" };
		}

		// A bus station's platforms are numbered like tracks.
		string WordOf(string? platform) =>
			platform?.StartsWith(strings.Journey.PlatformShort, StringComparison.Ordinal) == true ? strings.Journey.PlatformShort : strings.Journey.TrackShort;

		static string Say(string format, string what) => string.Format(System.Globalization.CultureInfo.CurrentCulture, format, what);

		Steps = steps;
		StepsStatus = path.Steps.Count == 0 ? strings.Journey.DirectionsNone : path.MayHaveStairs ? strings.Journey.DirectionsStairs : null;

		if (path.Steps.Count > 0)
		{
			int meters = Math.Max(10, (int)Math.Round(path.Meters / 10.0) * 10);

			OnMeasured(path.Duration,
				string.Format(System.Globalization.CultureInfo.CurrentCulture, strings.Departures.Metres, meters), strings.Journey);
		}
	}

	/// <summary>What is left after the walk; null while the walk is not known or the vehicle waits.</summary>
	public TimeSpan? Spare { get; set; }

	/// <summary>One late minute and the change is gone: its time wears the warning colour.</summary>
	public bool IsTight => Spare < TimeSpan.FromMinutes(2);

	/// <summary>The walk's chip: its minutes, and its length once the way is known. Where it leads says the next row.</summary>
	public string? WalkText { get; set => SetProperty(ref field, value, [nameof(HasWalk), nameof(HasWalkText)]); }

	/// <summary>An empty chip says nothing: without minutes or metres the way's toggle stands alone.</summary>
	public bool HasWalkText => !string.IsNullOrEmpty(WalkText);

	/// <summary>The walk is worth a line: its minutes are known, or its way can be shown.</summary>
	public bool HasWalk => WalkText is not null || HasDirections;

	/// <summary>Larger text (simple mode has it too) keeps to the minutes: the chip fits beside the map icon and the row keeps its height.</summary>
	protected virtual void OnMeasured(TimeSpan? duration, string length, JourneyStrings strings) =>
		WalkText = string.IsNullOrEmpty(WalkText) ? length : Theme.TextFactor > 1 ? WalkText : $"{WalkText} \u00b7 {length}";
}

/// <summary>A stop where a leg starts or ends (or the journey's walking start/end).</summary>
public sealed partial class StopRow : TimelineRow
{
	public required string Time { get; init; }

	/// <summary>The moment <see cref="Time"/> shows.</summary>
	public DateTimeOffset? At { get; init; }

	public string? DelayText { get; init; }

	public required string Name { get; set; }

	/// <summary>City/region under the name; null when none applies or the row before already says it.</summary>
	public string? Place { get; set; }

	/// <summary>The stop itself, where a ride starts or ends.</summary>
	public Station? Stop { get; init; }

	public string? PlatformText { get; init; }

	public required Color NodeColor { get; init; }

	/// <summary>Occupancy at this stop; Unknown hides the indicator.</summary>
	public OccupancyLevel Occupancy { get; set; } = OccupancyLevel.Unknown;

	/// <summary>The vehicle is ahead of the timetable: the difference is good news, not a delay.</summary>
	public bool IsEarly { get; init; }

	public bool HasPlatform => PlatformText is not null;

	/// <summary>The vehicle skips this stop where the journey gets on (start) or off (end).</summary>
	public bool IsNotServed { get; init; }
}

/// <summary>A stop between departure and arrival, shown when a leg is expanded.</summary>
public sealed partial class IntermediateRow : TimelineRow
{
	public required string Time { get; init; }

	public required string Name { get; set; }

	public string? Place { get; set; }

	/// <summary>A stopover of the search the ride goes through: an open dot.</summary>
	public bool IsStopover { get; init; }

	public string? DelayText { get; init; }

	public bool IsEarly { get; init; }

	public bool IsNotServed { get; init; }

	public OccupancyLevel Occupancy { get; set; } = OccupancyLevel.Unknown;
}

/// <summary>Line, direction and duration of a ride, with the expand toggle.</summary>
public sealed partial class LegRow : TimelineRow
{
	/// <summary>The journey view model whose commands the row's buttons run (bound directly: no ancestor lookup per row).</summary>
	public DDjourneys.Pages.JourneyViewModel? Owner { get; set; }

	public required string LineText { get; init; }

	/// <summary>The ride this row shows (the journey view model asks for alternatives to it).</summary>
	public JourneyLeg? Source { get; init; }

	public required ChipLook Look { get; init; }

	public string? Direction { get; init; }

	public required string DurationText { get; init; }

	public string? FeaturesText { get; init; }

	/// <summary>"Runs Mon–Fri" (or the provider's wording); null when the service runs every day or the provider does not say.</summary>
	public string? OperatingText { get; init; }

	/// <summary>The facts under the line, a line each: stopovers it goes through, features, operating days.</summary>
	public string FactsText => string.Join('\n', new[] { ThroughText, FeaturesText, OperatingText }.Where(fact => fact is not null));

	public bool HasFacts => ThroughText is not null || FeaturesText is not null || OperatingText is not null;

	/// <summary>Occupancy of the vehicle on this ride.</summary>
	public OccupancyLevel Occupancy { get; init; } = OccupancyLevel.Unknown;

	/// <summary>The dots beside the line: the vehicle's own level, else the level where one boards.</summary>
	public OccupancyLevel Dots { get; set; } = OccupancyLevel.Unknown;

	public bool IsCancelled { get; init; }

	/// <summary>When the vehicle is under way (real-time times); the ride is "in progress" only between them.</summary>
	public DateTimeOffset? ActiveFrom { get; init; }

	public DateTimeOffset? ActiveUntil { get; init; }

	/// <summary>True while the ride is under way. Evaluated against the clock, so it ends when the ride does.</summary>
	public bool IsActive
	{
		get
		{
			DateTimeOffset now = Format.Now();

			return !IsCancelled
				&& ActiveFrom is { } from
				&& ActiveUntil is { } until
				&& now >= from
				&& now <= until;
		}
	}

	/// <summary>Called by the page's clock: tells the view when "in progress" starts or ends.</summary>
	public void RefreshActive()
	{
		bool active = IsActive;

		if (active != _wasActive)
		{
			_wasActive = active;

			OnPropertyChanged(nameof(IsActive));
		}
	}

	private bool _wasActive;

	public IReadOnlyList<IntermediateRow> Intermediates { get; init; } = [];

	public bool HasDirection => Direction is not null;

	/// <summary>The provider can swap this ride for an earlier or later one (set by the journey page).</summary>
	public bool CanSwapRide { get; set => SetProperty(ref field, value, [nameof(HasTools)]); }

	/// <summary>The row under the line: its stops on the left, what one can do with the ride on the right.</summary>
	public bool HasTools => HasIntermediates || CanShowLive || CanSwapRide;

	/// <summary>The ride has a line, so its vehicle can be followed (by its own position, else by its times).</summary>
	public bool CanShowLive => LineNumber.Length > 0 && Source is { } leg && leg.Mode.IsRide();

	public string LineNumber => LineText.Trim();

	public bool HasIntermediates => Intermediates.Count > 0;

	public bool IsExpanded
	{
		get;
		set => SetProperty(ref field, value, [nameof(ChevronRotation)]);
	}

	/// <summary>"5 stops · 14 min"; the chevron beside it says whether they are unfolded.</summary>
	public string StopsText =>
		$"{Format.Count(LocalizationService.Current.CurrentStrings.Journey.MultipleStops, Intermediates.Count)} \u00b7 {DurationText}";

	/// <summary>A ride without stops in between says its minutes beside the line; with them the destination gets that room.</summary>
	public bool ShowsDuration => !HasIntermediates;

	/// <summary>"via Conertplatz": the stopovers of the search this ride goes through; null without one.</summary>
	public string? ThroughText =>
		string.Join(", ", Intermediates.Where(stop => stop.IsStopover).Select(stop => stop.Name)) is { Length: > 0 } through
			? string.Format(System.Globalization.CultureInfo.CurrentCulture, LocalizationService.Current.CurrentStrings.Plan.Via, through)
			: null;

	/// <summary>Filled triangle: pointing down when collapsed, up when expanded.</summary>
	public double ChevronRotation => IsExpanded ? 180 : 0;
}

/// <summary>One individual movement of its own between two places (a walk, or the bike ride of the feeder).</summary>
public sealed partial class WalkRow : WalkPathRow
{
	/// <summary>The walk stays inside one stop: the row has no place of its own.</summary>
	public bool IsInside { get; init; }

	/// <summary>"within the stop Pl. 3 → Pl. 1", or the time left after a walk between two rides.</summary>
	public string? Caption { get; init; }

	public bool IsWarned => IsTight && !HasRisk;

	/// <summary>Why the ride after the walk may be missed; null when nothing speaks for it.</summary>
	public string? RiskText { get; init; }

	public bool HasRisk => RiskText is not null;
}

/// <summary>One step of a walk: its glyph (an arrow is the right arrow turned by <paramref name="Rotation"/>), the way and its length.</summary>
public sealed record WalkStepRow(Controls.IconGlyph Glyph, double Rotation, string Text, string Description)
{
	/// <summary>
	/// The first step. "Straight on" means nothing to someone who has just got off or left the house: it is told by the
	/// vehicle's direction of travel, from the door of a house, or else by the compass. A way named like the stop
	/// one starts at stays unnamed: it would send people to the street of that name.
	/// </summary>
	/// <param name="stop">The stop it starts at; null at a house.</param>
	/// <param name="track">What a numbered platform is called there: "Tr." or "Pl.".</param>
	public static WalkStepRow First(WalkPath path, double? travel, string? stop, string track, IUiStrings strings)
	{
		JourneyStrings journey = strings.Journey;
		WalkStep step = path.Steps[0];

		if (step.Way is WalkWay.Street or WalkWay.Crossing && step.IsNamedLike(stop)) step = step with { Name = string.Empty };

		string name = NameOf(step, track, journey);

		(Controls.IconGlyph glyph, double rotation, string where) = path.StartFrom(travel) switch
		{
			WalkStart.Ahead => (Controls.IconGlyph.ArrowRight, -90.0, journey.StartAhead),
			WalkStart.Back => (Controls.IconGlyph.ArrowRight, 90.0, journey.StartBack),
			WalkStart.Left => (Controls.IconGlyph.ArrowRight, 180.0, journey.StartLeft),
			WalkStart.Right => (Controls.IconGlyph.ArrowRight, 0.0, journey.StartRight),
			_ when stop is null && path.OutOfHouse is { } side =>
				side == WalkStart.Left ? (Controls.IconGlyph.ArrowRight, 180.0, journey.HouseLeft) : (Controls.IconGlyph.ArrowRight, 0.0, journey.HouseRight),
			_ when path.Heading is { } heading => (Controls.IconGlyph.Compass, 0.0, journey.CompassPoints.Split('|')[(int)Math.Round(heading / 45.0) % 8]),
			_ => (Controls.IconGlyph.ArrowRight, -90.0, string.Empty)
		};

		string text = name.Length == 0 ? where : where.Length == 0 ? name : $"{name}, {where}";

		if (text.Length == 0) text = journey.TurnStraight;

		return Row(glyph, rotation, text, step, strings);
	}

	/// <summary>
	/// A later step. A way with a name is told by it, the arrow says the turn. Where the name says little (none, lights,
	/// the same drive again) the turn is said in words: "Right over the lights", "Left \u00b7 40 m".
	/// </summary>
	/// <param name="again">The way is called like the one before it.</param>
	/// <param name="track">What a numbered platform is called: "Tr." or "Pl.".</param>
	public static WalkStepRow Of(WalkStep step, bool again, string track, IUiStrings strings)
	{
		JourneyStrings journey = strings.Journey;

		(double rotation, string turn) = step.Turn switch
		{
			WalkTurn.SlightLeft => (-135.0, journey.TurnSlightLeft),
			WalkTurn.Left => (180.0, journey.TurnLeft),
			WalkTurn.SharpLeft => (135.0, journey.TurnSharpLeft),
			WalkTurn.SlightRight => (-45.0, journey.TurnSlightRight),
			WalkTurn.Right => (0.0, journey.TurnRight),
			WalkTurn.SharpRight => (45.0, journey.TurnSharpRight),
			_ => (-90.0, journey.TurnStraight)
		};

		string name = NameOf(step, track, journey);
		bool isCrossing = step is { Way: WalkWay.Crossing, Name.Length: 0 } or { Way: WalkWay.Zebra or WalkWay.Rails };
		bool saysTurn = again && (step.Way is not (WalkWay.Street or WalkWay.Stairs or WalkWay.Lift) || name.Contains(" / ", StringComparison.Ordinal));
		string text = isCrossing ? $"{turn} {name}" : name.Length == 0 || saysTurn ? turn : name;

		// Stairs straight ahead show stairs: an arrow up would contradict "downward".
		WalkStepRow row = step is { Way: WalkWay.Stairs, Turn: WalkTurn.Straight }
			? Row(Controls.IconGlyph.Stairs, 0, text, step, strings)
			: Row(Controls.IconGlyph.ArrowRight, rotation, text, step, strings);

		// The arrow is only seen: spoken, every step begins with its turn.
		return text.StartsWith(turn, StringComparison.Ordinal) ? row : row with { Description = $"{turn}, {row.Description}" };
	}

	/// <summary>How long a crossing or a lift is helps nobody, and of stairs the map does not know it; every other way says its metres.</summary>
	private static WalkStepRow Row(Controls.IconGlyph glyph, double rotation, string text, WalkStep step, IUiStrings strings)
	{
		text = $"{char.ToUpper(text[0], System.Globalization.CultureInfo.CurrentCulture)}{text[1..]}";

		if (step.Way is WalkWay.Crossing or WalkWay.Zebra or WalkWay.Rails or WalkWay.Stairs or WalkWay.Lift) return new(glyph, rotation, text, text);

		string length = string.Format(System.Globalization.CultureInfo.CurrentCulture, strings.Departures.Metres, step.Meters);

		return new(glyph, rotation, $"{text}\u00a0\u00b7\u00a0{length}", $"{text}, {length}");
	}

	private static string NameOf(WalkStep step, string track, JourneyStrings journey) => step.Way switch
	{
		WalkWay.Track => $"{track} {step.Name}",
		WalkWay.Platform => journey.AlongPlatform,
		WalkWay.Crossing when step.Name.Length > 0 => string.Format(System.Globalization.CultureInfo.CurrentCulture, journey.CrossStreet, step.Name),
		WalkWay.Crossing => journey.CrossAtLights,
		WalkWay.Zebra => journey.CrossAtZebra,
		WalkWay.Rails => journey.CrossRails,
		WalkWay.Stairs => step.Rise switch { > 0 => journey.StairsUp, < 0 => journey.StairsDown, _ => journey.Stairs },
		WalkWay.Lift => step.Rise switch { > 0 => journey.LiftUp, < 0 => journey.LiftDown, _ => journey.Lift },
		WalkWay.Ramp => journey.Ramp,
		WalkWay.Passage => journey.Passage,
		WalkWay.Access => journey.AccessRoad,
		_ => step.Name
	};
}

/// <summary>Arrival of one ride and departure of the next, at the same place.</summary>
public sealed partial class InterchangeRow : WalkPathRow
{
	public required string ArrivalTime { get; init; }

	public string? ArrivalDelay { get; init; }

	public required string DepartureTime { get; init; }

	/// <summary>The departure stands right below the ring, the arrival right above it; a change without one shows only the arrival.</summary>
	public bool ShowsDeparture => DepartureTime.Length > 0;

	public string? DepartureDelay { get; init; }

	public required string Name { get; set; }

	public string? Place { get; set; }

	/// <summary>Occupancy on departure (start of the outgoing ride).</summary>
	public OccupancyLevel DepartureOccupancy { get; set; } = OccupancyLevel.Unknown;

	public string? ConnectionText { get; init; }

	public string? WaitText { get; set => SetProperty(ref field, value, [nameof(IsTight), nameof(IsWarned)]); }

	/// <summary>
	/// At a larger text size the wait has a line of its own: "5 min wait" may not fit beside the platforms where
	/// "2 min spare", known a moment later, does, and the row would shrink under the finger.
	/// </summary>
	public Microsoft.Maui.Layouts.FlexBasis WaitBasis { get; } =
		Theme.TextFactor > 1 ? new(1, true) : Microsoft.Maui.Layouts.FlexBasis.Auto;

	/// <summary>The whole time at the change, as long as nobody knows how much of it is the walk; null otherwise.</summary>
	public TimeSpan? Wait { get; init; }

	public string? RiskText { get; init; }

	/// <summary>Says the connecting vehicle waits (ensured connection); null otherwise.</summary>
	public string? AssuranceText { get; init; }

	public bool HasAssurance => AssuranceText is not null;

	public bool HasConnection => ConnectionText is not null;

	/// <summary>The warning icon stands once: at the risk line when there is one, else at the tight time.</summary>
	public bool IsWarned => IsTight && !HasRisk;

	public bool HasRisk => RiskText is not null;

	/// <summary>"tight at your pace" - the walk of this change only just works for a faster pace than the user's setting.</summary>
	public string? PaceText { get; init; }

	/// <summary>Why this change cannot be made; null when it can.</summary>
	public string? BlockText { get; init; }

	public bool HasBlock => BlockText is not null;

	public required Color NodeColor { get; init; }

	public bool ArrivalIsEarly { get; init; }

	public bool DepartureIsEarly { get; init; }

	protected override void OnMeasured(TimeSpan? duration, string length, JourneyStrings strings)
	{
		if (WalkText is null && duration is { } exact)
		{
			TimeSpan walk = JourneyFeasibility.WalkMinutes(exact);

			Walk = walk;
			WalkText = Format.Duration(walk);

			if (Wait is { } wait)
			{
				TimeSpan left = HasAssurance && walk > wait ? TimeSpan.Zero : wait - walk;

				Spare = HasAssurance ? null : left;
				string? before = WaitText;

				WaitText = Format.Wait(left, spare: true, strings);

				if (!string.IsNullOrEmpty(before)) Description = Description.Replace(before, WaitText, StringComparison.Ordinal);

				IsMissed |= left < TimeSpan.Zero;
			}
		}

		base.OnMeasured(duration, length, strings);
	}
}

/// <summary>A message from the provider (leg notice, or a note on a boundary).</summary>
public sealed partial class NoticeRow : TimelineRow
{
	public required string Text { get; init; }

	/// <summary>All notices of one place (a leg, a change), shown together in ONE card; null for a single notice.</summary>
	public IReadOnlyList<string>? Texts { get; init; }

	public bool Expanded { get; init; }

	public bool Technical { get; init; }
}

/// <summary>One ticket the provider quotes for a journey: one compact line, the price on the right.</summary>
public sealed class FareRow
{
	/// <summary>The journey view model whose commands the row's buttons run (bound directly: no ancestor lookup per row).</summary>
	public DDjourneys.Pages.JourneyViewModel? Owner { get; init; }

	public required string Name { get; init; }

	public required string PriceText { get; init; }

	/// <summary>Tariff level, validity and the passengers it is for, in one line.</summary>
	public string? Detail { get; init; }

	public bool HasDetail => !string.IsNullOrWhiteSpace(Detail);

	/// <summary>The ticket for the passenger set in the options (the one cards and shares name).</summary>
	public bool IsPreferred { get; init; }

	/// <summary>Where this ticket is sold, when the provider or the transport authority names a page.</summary>
	public Uri? Link { get; init; }

	public bool HasLink => Link is not null;

	/// <summary>Another ticket of the list has a buy button: this row leaves its place free.</summary>
	public bool KeepsLinkPlace { get; set; }

	/// <summary>A ticket the passenger already owns a covering one for: shown struck through, without its buy button.</summary>
	public bool IsStruck { get; init; }

	public TextDecorations TextDecorations => IsStruck ? TextDecorations.Strikethrough : TextDecorations.None;

	public string AccessibilityText => HasDetail ? $"{Name}, {Detail}, {PriceText}" : $"{Name}, {PriceText}";
}

/// <summary>
/// How an on-demand leg is booked: the words of the app, the contact and the link of the provider's
/// data (see OnDemandBooking). The link is the ceiling of what the app does.
/// </summary>
public sealed partial class OnDemandRow : TimelineRow
{
	/// <summary>The journey view model whose commands the row's buttons run (bound directly: no ancestor lookup per row).</summary>
	public DDjourneys.Pages.JourneyViewModel? Owner { get; set; }

	/// <summary>What the passenger has to do ("on demand: book this ride before it starts").</summary>
	public required string Text { get; init; }

	/// <summary>The provider's own booking contact (a phone number) when the data carries one; the label of the link then.</summary>
	public string? ContactText { get; init; }

	/// <summary>Where to book: the provider's page or number, else the authority's page. Never null.</summary>
	public required Uri Link { get; init; }

	/// <summary>The words on the link when the data carries no contact of its own.</summary>
	public required string LinkText { get; init; }

	public string Label => ContactText ?? LinkText;
}

/// <summary>What the timeline shows; comes from the user's settings.</summary>
public sealed record TimelineOptions(
	bool ShowWalking = true,
	bool ExpandNotices = false,
	bool Technical = false,
	bool ShowOccupancy = true,
	bool ShowPlatforms = true,
	bool ExpandStops = false,

	// The user's walk pace (routing preferences); null keeps the old wording everywhere.
	WalkingPace? Pace = null);

/// <summary>
/// Turns TimelineBuilder items into display rows. Two rides joined by a boundary
/// become one interchange row instead of an arrival row plus a departure row.
/// </summary>
public static class TimelineRowFactory
{
	private const string Dash = "\u2013";

	/// <summary>Two platforms closer than this are one place: there is no way to describe.</summary>
	private const double SamePlatformMeters = 15;

	/// <param name="stopovers">The stopovers of the search: the ones a ride only goes through are marked among its stops.</param>
	public static IReadOnlyList<TimelineRow> Build(Journey journey, TimelineOptions? options = null, IReadOnlyList<Stopover>? stopovers = null)
	{
		options ??= new TimelineOptions();

		List<TimelineRow> rows = [];
		IReadOnlyList<StopTime> passed = ViaRouting.PassedStops(journey, stopovers ?? []);
		JourneyStay? stay = null;
		double? travel = null;

		foreach ((Journey stretch, JourneyStay? after) in ViaRouting.Stretches(journey))
		{
			List<TimelineRow> next = BuildStretch(stretch, options, passed);

			if (stay is not null)
			{
				JoinAtStopover(rows, next, stay.Stop.Minutes > 1, travel);
			}

			rows.AddRange(next);
			stay = after;
			travel = stretch.Legs is [.., { IsRide: true } last] ? GeoMath.HeadingAtEnd(last.Path) : null;
		}

		KeepNewPlaces(rows, PlaceOf(journey.Origin ?? journey.From));
		KeepNewOccupancy(rows);

		return rows;
	}

	/// <summary>
	/// The dots describe the vehicle, so they stand beside its line (the level where one boards) and among its stops
	/// wherever it gets fuller or emptier. The time column carries times only.
	/// </summary>
	private static void KeepNewOccupancy(List<TimelineRow> rows)
	{
		OccupancyLevel boarded = OccupancyLevel.Unknown;

		foreach (TimelineRow row in rows)
		{
			switch (row)
			{
				case StopRow stop:
					boarded = stop.Occupancy;
					stop.Occupancy = OccupancyLevel.Unknown;
					break;

				case InterchangeRow change:
					boarded = change.DepartureOccupancy;
					change.DepartureOccupancy = OccupancyLevel.Unknown;
					break;

				case LegRow leg:
					leg.Dots = leg.Occupancy != OccupancyLevel.Unknown ? leg.Occupancy : boarded;
					boarded = OccupancyLevel.Unknown;
					int before = Dots(leg.Dots);

					foreach (IntermediateRow stop in leg.Intermediates)
					{
						int now = Dots(stop.Occupancy);
						stop.Occupancy = News(stop.Occupancy, before);
						before = now;
					}

					break;
			}
		}

		static int Dots(OccupancyLevel level) => Controls.OccupancyIndicator.DotsFor(level);

		static OccupancyLevel News(OccupancyLevel level, int before) => Dots(level) == before ? OccupancyLevel.Unknown : level;
	}

	/// <summary>
	/// The city of a stop is news only where it is another one than at the stop before; the first is the one the page's
	/// header names under the start (<paramref name="city"/>). The names lose their city first: without it the row
	/// could not take it off any more ("Dresden Bahnhof Mitte").
	/// </summary>
	private static void KeepNewPlaces(List<TimelineRow> rows, string? city)
	{
		foreach (TimelineRow row in rows)
		{
			switch (row)
			{
				case StopRow stop:
					stop.Name = StopLabel.NameFor(stop.Name, stop.Place);
					(stop.Place, city) = (NewPlace(stop.Place, city), stop.Place);
					break;

				case InterchangeRow change:
					change.Name = StopLabel.NameFor(change.Name, change.Place);
					(change.Place, city) = (NewPlace(change.Place, city), change.Place);
					break;

				// Folded or not: the stops of a ride follow the one it starts at.
				case LegRow leg:
					string? passing = city;

					foreach (IntermediateRow stop in leg.Intermediates)
					{
						stop.Name = StopLabel.NameFor(stop.Name, stop.Place);
						(stop.Place, passing) = (NewPlace(stop.Place, passing), stop.Place);
					}

					break;
			}
		}

		static string? NewPlace(string? place, string? before) =>
			string.Equals(place, before, StringComparison.CurrentCultureIgnoreCase) ? null : place;
	}

	/// <summary>
	/// The end of one stretch and the start of the next as one row: the place, how long one is there (a stay that was
	/// asked for, else a wait) and where it goes on. Nothing is said about missing it unless it no longer fits.
	/// </summary>
	/// <param name="travel">The direction of the vehicle one arrives with.</param>
	private static void JoinAtStopover(List<TimelineRow> rows, List<TimelineRow> next, bool asked, double? travel)
	{
		int last = rows.FindLastIndex(row => row is StopRow);
		int first = next.FindIndex(row => row is StopRow);

		if (last < 0 || first < 0) return;

		var came = (StopRow)rows[last];
		var goes = (StopRow)next[first];

		JourneyStrings strings = LocalizationService.Current.CurrentStrings.Journey;

		TimeSpan? stay = goes.At - came.At;
		string? length = stay >= TimeSpan.FromMinutes(1) ? $"{Format.Duration(stay.Value)} {(asked ? strings.Stay : strings.Wait)}" : null;

		// What is only waited for shrinks by the walk between the platforms once that is known; a stay is what was asked for.
		bool waits = !asked && length is not null;
		(Station? from, Station? to) = PlatformWalk(came.Stop, goes.Stop);

		string? platforms =
			came.PlatformText is null || goes.PlatformText is null || came.PlatformText == goes.PlatformText
				? came.PlatformText ?? goes.PlatformText
				: $"{came.PlatformText} \u2192 {goes.PlatformText}";

		string? block =
			came.IsNotServed || goes.IsNotServed
				? string.Format(System.Globalization.CultureInfo.CurrentCulture, strings.BlockNotServed, came.IsNotServed ? came.Name : goes.Name)
				: stay < TimeSpan.Zero ? strings.ConnectionUnreachable : null;

		rows[last] =
			new InterchangeRow
			{
				ArrivalTime = came.Time,
				ArrivalDelay = came.DelayText,
				ArrivalIsEarly = came.IsEarly,
				DepartureTime = goes.Time,
				DepartureDelay = goes.DelayText,
				DepartureIsEarly = goes.IsEarly,
				DepartureOccupancy = goes.Occupancy,
				Name = came.Name,
				Place = came.Place,
				WaitText = waits ? length : null,
				Wait = waits ? stay : null,
				ConnectionText = JoinText(waits ? null : length, came.Name == goes.Name ? null : $"{strings.ContinueFrom} {goes.Name}", platforms),
				BlockText = block,
				From = from,
				To = to,
				FromPlatform = came.PlatformText,
				ToPlatform = goes.PlatformText,
				Travel = travel,
				NodeColor = goes.NodeColor,
				RailTop = came.RailTop,
				RailBottom = goes.RailBottom,
				Description = $"{came.Name}, {came.Time}\u2013{goes.Time}" + (length is null ? string.Empty : $", {length}")
			};

		next.RemoveAt(first);

		// A walk inside the stop is part of the stay.
		for (int i = first - 1; i >= 0; i--)
		{
			if (next[i] is WalkRow { IsInside: true }) next.RemoveAt(i);
		}

		for (int i = rows.Count - 1; i > last; i--)
		{
			if (rows[i] is WalkRow { IsInside: true }) rows.RemoveAt(i);
		}
	}

	/// <summary>The direction of the ride one gets off right before item <paramref name="index"/>; null after anything else.</summary>
	private static double? TravelBefore(IReadOnlyList<TimelineItem> items, int index)
	{
		do index--;
		while (index >= 0 && items[index] is BoundaryItem);

		return index >= 0 && items[index] is RideItem ride ? GeoMath.HeadingAtEnd(ride.Leg.Path) : null;
	}

	/// <summary>The walk between two platforms of one stop, when both are on the map and apart; else nothing.</summary>
	private static (Station? From, Station? To) PlatformWalk(Station? from, Station? to)
	{
		bool apart =
			from is { Latitude: { } latitude, Longitude: { } longitude }
			&& to is { Latitude: { } toLatitude, Longitude: { } toLongitude }
			&& Station.Same(from, to)
			&& GeoMath.DistanceMeters(latitude, longitude, toLatitude, toLongitude) >= SamePlatformMeters;

		return apart ? (from, to) : default;
	}

	private static List<TimelineRow> BuildStretch(Journey journey, TimelineOptions options, IReadOnlyList<StopTime> passed)
	{
		IReadOnlyList<TimelineItem> items = TimelineBuilder.Build(journey);

		List<TimelineRow> rows = [];

		if (items.Count > 0 && items[0] is BoundaryItem accessWalk)
		{
			// The walk starts where the passenger searched from. Without that place (or when it is
			// the very stop the vehicle leaves from) there is no separate starting point to show.
			if (ShowsWalk(accessWalk, options)
				&& accessWalk.Origin is { } start
				&& !WalkStaysInStop(items, 0, accessWalk))
			{
				rows.Add(
					EndpointStop(start.Name, PlaceOf(start), journey.Departure, Colors.Transparent, RailOf(items, 0, options)));
			}
		}
		else if (items.Count > 0 && items[0] is WalkItem firstWalk)
		{
			rows.Add(
				EndpointStop(
					firstWalk.Leg.From.Name,
					PlaceOf(firstWalk.Leg.From),
					firstWalk.EffectiveDeparture ?? firstWalk.Leg.EffectiveDeparture,
					Colors.Transparent,
					RailOf(items, 0, options),
					options.ShowPlatforms
						? PlatformText(firstWalk.Leg.DeparturePlatform, firstWalk.Leg.DeparturePlatformKind)
						: null));
		}
		else if (items.Count > 0 && items[0] is BikeItem firstBike)
		{
			rows.Add(EndpointStop(firstBike.Leg.From.Name, PlaceOf(firstBike.Leg.From), firstBike.Leg.EffectiveDeparture, Colors.Transparent, RailOf(items, 0, options)));
		}

		for (int i = 0; i < items.Count; i++)
		{
			switch (items[i])
			{
				case RideItem ride:
					AddRide(rows, items, i, ride.Leg, options, passed);
					break;

				case WalkItem walk:
					if (options.ShowWalking)
					{
						string walkTime =
							Format.Duration(walk.EffectiveDeparture ?? walk.Leg.EffectiveDeparture,
								walk.EffectiveArrival ?? walk.Leg.EffectiveArrival);

						JourneyStrings strings = LocalizationService.Current.CurrentStrings.Journey;

						// A footpath between two stops of the same name (another platform of the
						// same stop, or the provider's own access path) must not read as
						// "walk to the place you are already at".
						bool insideStop = Station.Same(walk.Leg.From, walk.Leg.To);

						string? platforms =
							insideStop
								&& options.ShowPlatforms
								? PlatformPair(walk.Leg.DeparturePlatform, walk.Leg.DeparturePlatformKind,
									walk.Leg.ArrivalPlatform, walk.Leg.ArrivalPlatformKind)
								: null;

						(Station? from, Station? to) = insideStop ? PlatformWalk(walk.Leg.From, walk.Leg.To) : (walk.Leg.From, walk.Leg.To);

						rows.Add(
							new WalkRow
							{
								WalkText = walkTime,
								Travel = TravelBefore(items, i),
								IsInside = insideStop,
								Caption = insideStop ? $"{strings.WithinStop} {platforms}".TrimEnd() : null,
								From = from,
								To = to,
								FromPlatform = PlatformText(walk.Leg.DeparturePlatform, walk.Leg.DeparturePlatformKind),
								ToPlatform = PlatformText(walk.Leg.ArrivalPlatform, walk.Leg.ArrivalPlatformKind),
								RailBottom = RailOf(items, i, options),
								Description =
									$"{strings.Walk} {walkTime} " +
									(insideStop
										? $"{strings.WithinStop} {platforms}".TrimEnd()
										: $"{strings.To} {StopLabel.Compose(walk.Leg.To)}")
							});
					}

					break;

				case BikeItem bike:
					rows.Add(BikeRow(bike.Leg));
					break;

				case BoundaryItem boundary:
					AddBoundary(rows, items, i, boundary, options);
					break;
			}
		}

		if (items.Count > 0 && items[^1] is WalkItem lastWalk)
		{
			rows.Add(
				EndpointStop(
					lastWalk.Leg.To.Name,
					PlaceOf(lastWalk.Leg.To),
					lastWalk.EffectiveArrival ?? lastWalk.Leg.EffectiveArrival,
					RailOf(items, items.Count - 1, options),
					Colors.Transparent,
					options.ShowPlatforms
						? PlatformText(lastWalk.Leg.ArrivalPlatform, lastWalk.Leg.ArrivalPlatformKind)
						: null));
		}
		else if (items.Count > 1
			&& items[^1] is BoundaryItem egressWalk
			&& ShowsWalk(egressWalk, options)
			&& !WalkStaysInStop(items, items.Count - 1, egressWalk))
		{
			rows.Add(
				EndpointStop(egressWalk.At.Name, PlaceOf(egressWalk.At), journey.Arrival,
					RailOf(items, items.Count - 1, options), Colors.Transparent));
		}

		return rows;
	}

	private static void AddRide(List<TimelineRow> rows, IReadOnlyList<TimelineItem> items, int i,
		JourneyLeg leg, TimelineOptions options, IReadOnlyList<StopTime> passed)
	{
		Color color = ModeColors.For(leg.Mode);

		JourneyStrings strings = LocalizationService.Current.CurrentStrings.Journey;

		bool departureMerged =
			i >= 2
			&& items[i - 1] is BoundaryItem
			&& items[i - 2] is RideItem before
			&& Station.Same(before.Leg.To, leg.From);

		bool arrivalMerged =
			i + 2 < items.Count
			&& items[i + 1] is BoundaryItem
			&& items[i + 2] is RideItem after
			&& Station.Same(leg.To, after.Leg.From);

		OccupancyLevel legOccupancy =
			options.ShowOccupancy ? leg.Vehicle?.Occupancy ?? OccupancyLevel.Unknown : OccupancyLevel.Unknown;

		if (!departureMerged)
		{
			rows.Add(RideStop(leg, true, color, RailOf(items, i - 1, options), color, options, strings));
		}

		var legRow =
			new LegRow
			{
				Source = leg,
				LineText = leg.Line?.Name ?? Format.TransportMode(leg.Mode),
				Look = ModeChips.For(leg.Mode),
				Direction =
					string.IsNullOrWhiteSpace(leg.Line?.Destination)
						? null
						: $"\u2192 {leg.Line!.Destination}",
				DurationText = Format.Duration(leg.EffectiveDeparture, leg.EffectiveArrival),
				FeaturesText = Features(leg.Vehicle?.Accessibility),
				OperatingText = OperatingDaysText.Describe(leg.OperatingDays,
					LocalizationService.Current.CurrentStrings.Extras),
				Occupancy = legOccupancy,
				IsCancelled = leg.IsCancelled,
				ActiveFrom = leg.EffectiveDeparture,
				ActiveUntil = leg.EffectiveArrival,
				Intermediates =
					(List<IntermediateRow>)
					[.. leg.Stops.Skip(1).Take(Math.Max(0, leg.Stops.Count - 2))
						.Select(
							stop =>
								new IntermediateRow
								{
									Time = TimeOf(stop.EffectiveDeparture ?? stop.EffectiveArrival),
									Name = stop.Station.Name,
									Place = PlaceOf(stop.Station),
									DelayText = Format.Delay(stop.DepartureDelay ?? stop.ArrivalDelay),
									IsEarly = IsEarly(stop.DepartureDelay ?? stop.ArrivalDelay),
									IsNotServed = stop.IsCancelled,
									IsStopover = !stop.IsCancelled && passed.Contains(stop),
									Occupancy =
										stop.IsCancelled
											? OccupancyLevel.Unknown
											: OccupancyAt(stop, options),
									RailBottom = color,
									Description =
										$"{TimeOf(stop.EffectiveDeparture ?? stop.EffectiveArrival)}, " +
										StopLabel.Compose(stop.Station) +
										(stop.IsCancelled ? $", {NotServed}" : string.Empty) +
										Spoken(
											stop.IsCancelled
												? OccupancyLevel.Unknown
												: OccupancyAt(stop, options),
											null)
								})],
				RailBottom = color,
				Description =
					$"{leg.Line?.Name ?? Format.TransportMode(leg.Mode)}{(leg.Line?.Destination is { Length: > 0 } towards ? $" {towards}" : string.Empty)}, " +
					Format.Duration(leg.EffectiveDeparture, leg.EffectiveArrival) +
					(leg.IsCancelled ? $", {strings.Cancelled}" : string.Empty)
			};

		rows.Add(legRow);

		// "Show intermediate stops by default": the rows are inserted exactly as a tap would.
		if (options.ExpandStops && legRow.HasIntermediates)
		{
			legRow.IsExpanded = true;

			rows.AddRange(legRow.Intermediates);
		}

		// An on-demand leg is booked, not boarded: how and where, from the provider's data (OnDemandBooking).
		if (OnDemandBooking.IsOnDemand(leg))
		{
			TicketStrings ticket = LocalizationService.Current.CurrentStrings.Ticket;

			rows.Add(
				new OnDemandRow
				{
					Text = ticket.OnDemandText,
					ContactText = OnDemandBooking.LabelOf(leg.BookingContact),
					Link = OnDemandBooking.LinkOf(leg.BookingContact),
					LinkText = ticket.OnDemandLink,
					RailBottom = color,
					Description = ticket.OnDemandText
				});
		}

		AddNotices(rows, leg.Notices, color, options);

		if (!arrivalMerged)
		{
			rows.Add(RideStop(leg, false, color, color, RailOf(items, i + 1, options), options, strings));
		}
	}

	private static string NotServed => LocalizationService.Current.CurrentStrings.WatchedLines.StopNotServed;

	/// <summary>The stop row where a ride starts (<paramref name="departing"/>) or ends.</summary>
	private static StopRow RideStop(JourneyLeg leg, bool departing, Color color, Color railTop,
		Color railBottom, TimelineOptions options, JourneyStrings strings)
	{
		DateTimeOffset? time = departing ? leg.EffectiveDeparture : leg.EffectiveArrival;
		TimeSpan? delayBy = departing ? leg.DepartureDelay : leg.ArrivalDelay;
		string? delay = Format.Delay(delayBy, onTime: true);
		Station stop = departing ? leg.From : leg.To;
		string? platform = departing
			? PlatformText(leg.DeparturePlatform, leg.DeparturePlatformKind)
			: PlatformText(leg.ArrivalPlatform, leg.ArrivalPlatformKind);
		StopTime? call = leg.Stops.Count == 0 ? null : departing ? leg.Stops[0] : leg.Stops[^1];
		OccupancyLevel occupancy = OccupancyAt(call, options);
		bool notServed = leg.IsRide
			&& (departing
				? leg.Stops.Count > 0 && leg.Stops[0].CannotBoard
				: leg.Stops.Count > 1 && leg.Stops[^1].CannotAlight);

		return new StopRow
		{
			Time = Format.TimeOrDash(time),
			At = time,
			DelayText = delay,
			IsEarly = IsEarly(delayBy),
			Name = stop.Name,
			Place = PlaceOf(stop),
			Stop = stop,
			PlatformText = options.ShowPlatforms ? platform : null,
			IsNotServed = notServed,
			NodeColor = color,
			Occupancy = occupancy,
			RailTop = railTop,
			RailBottom = railBottom,
			Description =
				$"{Format.TimeOrDash(time)}, {(departing ? strings.Depart : strings.Arrive)} {StopLabel.Compose(stop)}"
				+ (notServed ? $", {NotServed}" : string.Empty)
				+ Spoken(occupancy, platform)
		};
	}

	private static void AddBoundary(List<TimelineRow> rows, IReadOnlyList<TimelineItem> items, int i,
		BoundaryItem boundary, TimelineOptions options)
	{
		bool ridesAround =
			i > 0 && i + 1 < items.Count && items[i - 1] is RideItem && items[i + 1] is RideItem;

		bool between =
			ridesAround && Station.Same(((RideItem)items[i - 1]).Leg.To, ((RideItem)items[i + 1]).Leg.From);

		Color rail = RailOf(items, i, options);

		JourneyStrings strings = LocalizationService.Current.CurrentStrings.Journey;

		if (between)
		{
			JourneyLeg from = ((RideItem)items[i - 1]).Leg;

			JourneyLeg to = ((RideItem)items[i + 1]).Leg;

			// The row already names the place under the stop, so the continuation only repeats
			// the city when the next stop really is in another one.
			string continueName =
				string.Equals(from.To.Place, to.From.Place, StringComparison.OrdinalIgnoreCase)
					? to.From.Name
					: StopLabel.Compose(to.From);

			string? connectionText =
				JoinText(
					from.To.Name == to.From.Name ? null : $"{strings.ContinueFrom} {continueName}",
					options.ShowPlatforms
						? PlatformPair(from.ArrivalPlatform, from.ArrivalPlatformKind, to.DeparturePlatform,
							to.DeparturePlatformKind)
						: null);

			OccupancyLevel arrivalOccupancy =
				OccupancyAt(from.Stops.Count > 0 ? from.Stops[^1] : null, options);

			OccupancyLevel departureOccupancy = OccupancyAt(to.Stops.Count > 0 ? to.Stops[0] : null, options);

			string? block = ChangeBlock(from, to, strings, boundary.Ensured);

			(Station? walkFrom, Station? walkTo) = options.ShowWalking ? PlatformWalk(from.To, to.From) : default;

			rows.Add(
				new InterchangeRow
				{
					ArrivalTime = Format.TimeOrDash(from.EffectiveArrival),
					ArrivalDelay = Format.Delay(from.ArrivalDelay, onTime: true),
					DepartureTime = Format.TimeOrDash(to.EffectiveDeparture),
					DepartureDelay = Format.Delay(to.DepartureDelay, onTime: true),
					ArrivalIsEarly = IsEarly(from.ArrivalDelay),
					DepartureIsEarly = IsEarly(to.DepartureDelay),
					Name = from.To.Name,
					Place = PlaceOf(from.To),
					DepartureOccupancy = departureOccupancy,
					ConnectionText = connectionText,

					// What cannot work is said by the block alone, a walk that takes too long by this line alone.
					WaitText =
						boundary.ShowWait && (block is null || boundary.Wait >= TimeSpan.FromMinutes(1))
							? Format.Wait(boundary.Wait, boundary.Spare, strings) : null,
					Wait = boundary.ShowWait && !boundary.Spare && block is null ? boundary.Wait : null,
					Spare = boundary.ShowWait && boundary.Spare && !boundary.Ensured ? boundary.Wait : null,
					From = walkFrom,
					Arrives = from.EffectiveArrival,
					RideAfter = boundary.Ensured ? null : to,
					IsMissed = IsMissed(boundary, block, strings, walkFrom, walkTo),
					Walk = boundary.WalkTime,
					FromPlatform = PlatformText(from.ArrivalPlatform, from.ArrivalPlatformKind),
					ToPlatform = PlatformText(to.DeparturePlatform, to.DeparturePlatformKind),
					Travel = GeoMath.HeadingAtEnd(from.Path),
					To = walkTo,

					// Terse: the chip's walk icon says what the minutes are.
					WalkText =
						options.ShowWalking && boundary.WalkTime is { } walk ? Format.Duration(walk) : null,

					// A change that cannot be made says so instead of "may be missed".
					RiskText = boundary.Endangered && block is null && boundary.Wait >= TimeSpan.Zero ? strings.ConnectionMayBeMissed : null,

					// The user's own pace makes the difference between a comfortable change and a tight one.
					PaceText =
						options.Pace is { } pace
						&& boundary.Wait >= TimeSpan.Zero
						&& JourneyFeasibility.IsTightAtPace(boundary.WalkTime, boundary.Wait, pace)
							? string.Format(
								System.Globalization.CultureInfo.CurrentCulture,
								strings.PaceTight,
								Format.Duration(
									JourneyFeasibility.WalkAtPace(boundary.WalkTime ?? TimeSpan.Zero, pace)))
							: null,
					AssuranceText = boundary.Ensured && block is null ? strings.ConnectionGuaranteed : null,
					BlockText = block,
					NodeColor = ModeColors.For(to.Mode),
					RailTop = ModeColors.For(from.Mode),
					RailBottom = rail,
					Description =
						$"{strings.ChangeAt} {StopLabel.Compose(from.To)}, " +
						(block ?? (boundary.ShowWait ? Format.Wait(boundary.Wait, boundary.Spare, strings) : string.Empty)) +
						(connectionText is null ? string.Empty : $", {connectionText}") +
						(boundary.WalkTime is { } onFoot ? $", {strings.Walk} {Format.Duration(onFoot)}" : string.Empty) +
						(boundary.Endangered && block is null && boundary.Wait >= TimeSpan.Zero ? $", {strings.ConnectionMayBeMissed}" : string.Empty) +
						Spoken(arrivalOccupancy, null) + Spoken(departureOccupancy, null)
				});
		}
		else if (ridesAround)
		{
			JourneyLeg to = ((RideItem)items[i + 1]).Leg;

			// What is wrong with the change is said here as it is between two rides at one stop: the block's
			// own words when the times no longer fit, else the provider's warning. And it is said whether or
			// not the walk is shown - a change that cannot be made must never pass without a word.
			string? block = ChangeBlock(((RideItem)items[i - 1]).Leg, to, strings, boundary.Ensured);
			TimeSpan? stopWalk = ShowsWalk(boundary, options) ? boundary.WalkTime : null;

			// "2 min too short" says it all, in the row's own line under the walk.
			bool tooShort = block is null && stopWalk is not null && boundary.Wait < TimeSpan.Zero;
			string? risk = block ?? (boundary.Endangered && !tooShort ? strings.ConnectionMayBeMissed : null);

			if (stopWalk is not null || risk is not null)
			{
				string walkText = stopWalk is { } walk ? Format.Duration(walk) : string.Empty;

				rows.Add(new WalkRow
				{
					WalkText = walkText,
					Travel = TravelBefore(items, i),
					Caption = boundary.ShowWait && (tooShort || boundary.Wait >= TimeSpan.FromMinutes(1)) ? Format.Wait(boundary.Wait, boundary.Spare, strings) : null,
					Spare = boundary.ShowWait && boundary.Spare && !boundary.Ensured ? boundary.Wait : null,
					RiskText = risk,
					Arrives = ((RideItem)items[i - 1]).Leg.EffectiveArrival,
					RideAfter = boundary.Ensured ? null : to,
					IsMissed = IsMissed(boundary, block, strings),
					Walk = boundary.WalkTime,
					From = ((RideItem)items[i - 1]).Leg.To,
					To = to.From,
					FromPlatform = PlatformText(((RideItem)items[i - 1]).Leg.ArrivalPlatform, ((RideItem)items[i - 1]).Leg.ArrivalPlatformKind),
					ToPlatform = PlatformText(to.DeparturePlatform, to.DeparturePlatformKind),
					RailTop = rail,
					RailBottom = rail,
					Description =
						JoinText($"{strings.Walk} {walkText} {strings.To} {StopLabel.Compose(to.From)}".Replace("  ", " "),
							boundary.ShowWait && block is null ? Format.Wait(boundary.Wait, boundary.Spare, strings) : null, risk)!
				});
			}
		}
		else if (ShowsWalk(boundary, options) && boundary.WalkTime is { } walkTime)
		{
			// A walk between two points of the same stop must not read as "walk to where you are".
			bool insideStop = WalkStaysInStop(items, i, boundary);

			rows.Add(
				new WalkRow
				{
					WalkText = Format.Duration(walkTime),
					Travel = TravelBefore(items, i),
					IsInside = insideStop,
					Caption = insideStop ? strings.WithinStop : null,
					From = insideStop ? null : i == 0 ? boundary.Origin : (items[i - 1] as RideItem)?.Leg.To,
					To = insideStop ? null : boundary.At,
					FromPlatform = (i > 0 ? items[i - 1] as RideItem : null)?.Leg is { } came ? PlatformText(came.ArrivalPlatform, came.ArrivalPlatformKind) : null,
					ToPlatform = (i + 1 < items.Count ? items[i + 1] as RideItem : null)?.Leg is { } goes ? PlatformText(goes.DeparturePlatform, goes.DeparturePlatformKind) : null,

					// Without a starting/ending point to connect to, an in-stop walk draws no rail.
					RailTop = RailOf(items, i - 1, options),
					RailBottom = rail,
					Description =
						$"{strings.Walk} " +
						Format.Duration(walkTime) +
						(insideStop
							? $" {strings.WithinStop}"
							: $" {strings.To} {StopLabel.Compose(boundary.At)}")
				});
		}

		AddNotices(rows, boundary.Notes, rail, options);
	}

	/// <summary>
	/// The next ride cannot be reached: it leaves before one is there. A walk nobody quoted is measured after the page
	/// shows; until then the straight line between the platforms (at 0.9 m/s, for the detours) decides, in whole minutes
	/// like the time left on the page.
	/// </summary>
	private static bool IsMissed(BoundaryItem boundary, string? block, JourneyStrings strings, Station? from = null, Station? to = null)
	{
		if (boundary.Ensured || !boundary.ShowWait) return false;

		if (boundary.Wait < TimeSpan.Zero || block == strings.ConnectionUnreachable) return true;

		return boundary.WalkTime is null && block is null
			&& from is { Latitude: { } latitude, Longitude: { } longitude }
			&& to is { Latitude: { } toLatitude, Longitude: { } toLongitude }
			&& JourneyFeasibility.WalkMinutes(TimeSpan.FromSeconds(GeoMath.DistanceMeters(latitude, longitude, toLatitude, toLongitude) / 0.9)) > boundary.Wait;
	}

	/// <summary>All notices of a leg or change as one card (one row each), not one box per notice.</summary>
	private static void AddNotices(List<TimelineRow> rows, IEnumerable<string> notices, Color rail, TimelineOptions options)
	{
		List<string> texts = [.. notices.Where(n => !string.IsNullOrWhiteSpace(n)).Distinct()];

		if (texts.Count > 0)
		{
			rows.Add(
				new NoticeRow
				{
					Text = texts[0],
					Texts = texts,
					RailBottom = rail,
					Description = string.Join(". ", texts),
					Expanded = options.ExpandNotices,
					Technical = options.Technical
				});
		}
	}

	/// <summary>
	/// A walk before the first / after the last vehicle that begins or ends at the very stop the
	/// vehicle uses (only the platform changes), so there is no separate point to draw.
	/// </summary>
	private static bool WalkStaysInStop(IReadOnlyList<TimelineItem> items, int index,
		BoundaryItem boundary) =>
		index == 0
			? boundary.Origin is { } origin
				&& Station.Same(origin, boundary.At)
			: index == items.Count - 1
				&& items[index - 1] is RideItem ride
				&& Station.Same(ride.Leg.To, boundary.At);

	/// <summary>A walk before the first or after the last vehicle that the timeline shows.</summary>
	private static bool ShowsWalk(BoundaryItem boundary, TimelineOptions options) =>
		options.ShowWalking && boundary.WalkTime is { } walk && walk > TimeSpan.Zero;

	private static StopRow EndpointStop(string name, string? place, DateTimeOffset? time, Color top,
		Color bottom, string? platform = null) =>
		new()
		{
			Place = place,
			PlatformText = platform,
			Time = Format.TimeOrDash(time),
			At = time,
			Name = name,
			NodeColor = top.Equals(Colors.Transparent) ? bottom : top,
			RailTop = top,
			RailBottom = bottom,
			Description = $"{Format.TimeOrDash(time)}, {name}"
		};

	/// <summary>
	/// The one rule for the rail along an item: a vehicle has its colour, a walk from one place to another the walking
	/// colour (which draws dots, <see cref="IsOnFoot"/>). A change within a stop is no walk of its own, whatever way lies
	/// between its platforms: the rail goes on in the colour of the vehicle one changes to (at the end, the one left).
	/// Before the first item, behind the last one and along a walk that is not shown there is none.
	/// </summary>
	private static Color RailOf(IReadOnlyList<TimelineItem> items, int index, TimelineOptions options)
	{
		if (index < 0 || index >= items.Count) return Colors.Transparent;

		if (items[index] is BoundaryItem boundary)
		{
			if (index == 0 || index == items.Count - 1)
			{
				return ShowsWalk(boundary, options) && !WalkStaysInStop(items, index, boundary) ? WalkColor() : Colors.Transparent;
			}

			bool inStop = items[index - 1] is RideItem before && items[index + 1] is RideItem after && Station.Same(before.Leg.To, after.Leg.From);

			if (ShowsWalk(boundary, options) && !inStop) return WalkColor();
		}

		return Along(index, +1) ?? Along(index, -1) ?? WalkColor();

		Color? Along(int at, int step)
		{
			for (; at >= 0 && at < items.Count; at += step)
			{
				switch (items[at])
				{
					case RideItem ride:
						return ModeColors.For(ride.Leg.Mode);

					case BikeItem:
						return BikeColor();

					case WalkItem walk when !Station.Same(walk.Leg.From, walk.Leg.To):
						return WalkColor();
				}
			}

			return null;
		}
	}

	private static string? JoinText(params string?[] values)
	{
		string[] parts =
	[.. values.Where(value => !string.IsNullOrWhiteSpace(value)).Select(value => value!)];

		return parts.Length == 0 ? null : string.Join(" \u00b7 ", parts);
	}

	/// <summary>
	/// The city/village/region delivered with a stop (shown behind the name);
	/// null when absent or when the name already ends with it.
	/// </summary>
	private static string? PlaceOf(Station station) => StopLabel.PlaceFor(station.Name, station.Place);

	/// <summary>
	/// Why a change between two rides cannot be made: the stop is skipped on the way in or out, or by
	/// real time the next vehicle leaves before the first one arrives. Null when the change works.
	/// </summary>
	private static string? ChangeBlock(JourneyLeg from, JourneyLeg to, JourneyStrings strings, bool ensured = false)
	{
		if (from.Stops.Count > 1 && from.Stops[^1].CannotAlight)
		{
			return string.Format(System.Globalization.CultureInfo.CurrentCulture, strings.BlockNotServed, from.To.Name);
		}

		if (to.Stops.Count > 0 && to.Stops[0].CannotBoard)
		{
			return string.Format(System.Globalization.CultureInfo.CurrentCulture, strings.BlockNotServed, to.From.Name);
		}

		// The provider ensures the change (the next vehicle waits): the clock cannot make it unreachable.
		if (!ensured
			&& (from.RealtimeArrival.HasValue || to.RealtimeDeparture.HasValue)
			&& from.EffectiveArrival is { } arrival
			&& to.EffectiveDeparture is { } departure
			&& departure < arrival)
		{
			return strings.ConnectionUnreachable;
		}

		return null;
	}

	private static bool IsEarly(TimeSpan? delay) => Format.IsOnTime(delay);

	private static OccupancyLevel OccupancyAt(StopTime? stop, TimelineOptions options) =>
		options.ShowOccupancy && stop is { IsCancelled: false } ? stop.Occupancy : OccupancyLevel.Unknown;

	/// <summary>
	/// Appends occupancy and platform to a spoken description, so screen-reader users
	/// get what sighted users read off the dots.
	/// </summary>
	private static string Spoken(OccupancyLevel occupancy, string? platform)
	{
		string result = string.Empty;

		if (platform is not null)
		{
			result += $", {platform}";
		}

		if (FormatOccupancy(occupancy) is { } text)
		{
			result += $", {LocalizationService.Current.CurrentStrings.Journey.Occupancy}: {text}";
		}

		return result;
	}

	private static Color WalkColor() => ModeColors.For(TransitMode.Walk);

	private static Color BikeColor() => ModeColors.For(TransitMode.Bike);

	internal static bool IsOnFoot(Color rail) => rail.Equals(WalkColor());

	/// <summary>The feeder movement as a row: the compact track summary (distance, hills, riding time).</summary>
	private static WalkRow BikeRow(JourneyLeg leg)
	{
		JourneyStrings strings = LocalizationService.Current.CurrentStrings.Journey;

		string summary = string.Format(System.Globalization.CultureInfo.CurrentCulture, strings.BikeSummary,
			(leg.DistanceMeters ?? 0) / 1000.0, leg.AscentMeters ?? 0, leg.DescentMeters ?? 0,
			Format.Duration(leg.EffectiveDeparture, leg.EffectiveArrival));

		return
			new WalkRow
			{
				WalkText = summary,
				RailBottom = BikeColor(),
				Description = $"{summary} {strings.To} {StopLabel.Compose(leg.To)}"
			};
	}

	private static string TimeOf(DateTimeOffset? time) => time is { } value ? Format.Time(value) : Dash;

	/// <summary>
	/// "Steig 3" for a platform, "Gleis 3" for a railway track. When the provider did not say
	/// which, a short name is shown as "Steig/Gleis 3" rather than guessing; a longer one is shown as given.
	/// </summary>
	private static string? PlatformText(string? platform, PlatformKind kind)
	{
		if (string.IsNullOrWhiteSpace(platform)) return null;

		platform = platform.Trim();

		JourneyStrings strings = LocalizationService.Current.CurrentStrings.Journey;

		string? label =
			kind switch
			{
				// Short forms ("Pl. 4", "Tr. 9"): the timeline is read at a glance, not as prose.
				PlatformKind.Platform => strings.PlatformShort,
				PlatformKind.Railtrack => strings.TrackShort,
				_ => platform.Length <= 3 ? strings.PlatformShort : null
			};

		return label is null || platform.StartsWith(label,
				StringComparison.OrdinalIgnoreCase) ? platform : $"{label} {platform}";
	}

	private static string? PlatformPair(string? arrival, PlatformKind arrivalKind, string? departure,
		PlatformKind departureKind)
	{
		if (string.IsNullOrWhiteSpace(arrival) && string.IsNullOrWhiteSpace(departure)) return null;

		if (string.IsNullOrWhiteSpace(arrival)) return PlatformText(departure, departureKind);

		if (string.IsNullOrWhiteSpace(departure)) return PlatformText(arrival, arrivalKind);

		bool sameKind =
			arrivalKind == departureKind
			|| arrivalKind == PlatformKind.Unknown
			|| departureKind == PlatformKind.Unknown;

		if (sameKind && string.Equals(arrival, departure, StringComparison.OrdinalIgnoreCase))
		{
			return PlatformText(arrival, arrivalKind != PlatformKind.Unknown ? arrivalKind : departureKind);
		}

		return $"{PlatformText(arrival, arrivalKind)} \u2192 " + $"{PlatformText(departure, departureKind)}";
	}

	private static string? Features(AccessibilityInfo? info)
	{
		if (info is null) return null;

		JourneyStrings strings = LocalizationService.Current.CurrentStrings.Journey;

		List<string> values = [];

		if (info.LowFloor == true)
		{
			values.Add(strings.LowFloor);
		}

		if (info.WheelchairAccessible == true)
		{
			values.Add(strings.WheelchairAccessible);
		}

		if (info.BicycleAccessible == true)
		{
			values.Add(strings.BicycleAccessible);
		}

		return values.Count == 0 ? null : string.Join(" \u00b7 ", values);
	}

	internal static string? FormatOccupancy(OccupancyLevel? occupancy)
	{
		if (occupancy is null || occupancy == OccupancyLevel.Unknown) return null;

		JourneyStrings strings = LocalizationService.Current.CurrentStrings.Journey;

		return occupancy switch
		{
			OccupancyLevel.VeryLow => strings.OccupancyVeryLow,
			OccupancyLevel.Low => strings.OccupancyLow,
			OccupancyLevel.Medium => strings.OccupancyMedium,
			OccupancyLevel.High => strings.OccupancyHigh,
			OccupancyLevel.Full => strings.OccupancyFull,
			OccupancyLevel.Overloaded => strings.OccupancyOverloaded,
			_ => null
		};
	}
}