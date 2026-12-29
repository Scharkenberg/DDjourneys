namespace DDjourneys.Core.Models;

public enum JourneyBlockKind
{
	/// <summary>A ride of the journey does not run.</summary>
	RideCancelled,

	/// <summary>The vehicle runs but does not serve the stop where one gets on.</summary>
	BoardingNotServed,

	/// <summary>The vehicle runs but does not serve the stop where one gets off.</summary>
	AlightingNotServed,

	/// <summary>By the real-time data, the next ride leaves before one can get there.</summary>
	ConnectionBroken
}

/// <summary>The first thing that makes a journey impossible.</summary>
/// <param name="LegIndex">Index into <see cref="Journey.Legs"/> of the affected ride (for a broken connection: the ride that is missed).</param>
/// <param name="Stop">The affected stop, when one applies.</param>
/// <param name="Line">Line name of the affected ride, when known.</param>
public sealed record JourneyBlock(JourneyBlockKind Kind, int LegIndex, Station? Stop, string? Line);

/// <summary>
/// Decides whether a journey can still be travelled. The provider marks single facts (a trip cancelled,
/// a stop's arrival or departure cancelled); this combines them the way a passenger experiences them:
/// a tram that skips the stop where one gets on is as good as cancelled.
/// </summary>
public static class JourneyFeasibility
{
	public static JourneyBlock? Assess(Journey journey)
	{
		JourneyLeg? previousRide = null;
		int previousRideIndex = -1;

		for (int i = 0; i < journey.Legs.Count; i++)
		{
			JourneyLeg leg = journey.Legs[i];

			if (!leg.IsRide) continue;

			string? line = leg.Line?.Name;

			if (leg.IsCancelled) return new JourneyBlock(JourneyBlockKind.RideCancelled, i, leg.From, line);

			if (leg.Stops.Count > 0 && leg.Stops[0].CannotBoard)
			{
				return new JourneyBlock(JourneyBlockKind.BoardingNotServed, i, leg.Stops[0].Station, line);
			}

			if (leg.Stops.Count > 1 && leg.Stops[^1].CannotAlight)
			{
				return new JourneyBlock(JourneyBlockKind.AlightingNotServed, i, leg.Stops[^1].Station, line);
			}

			// Only real-time data can break a planned connection; the timetable itself is consistent.
			// Broken means certain: the next vehicle leaves before the previous one arrives. Footpaths are not
			// added (a change without a real footpath carries its whole wait as duration); a merely tight change
			// is the provider's "endangered" flag, not an impossibility.
			// An ensured connection (the next vehicle waits) is never broken by the clock: the provider's
			// departure time may still show the timetable while the vehicle is held back.
			if (previousRide is not null
				&& !IsEnsuredChange(journey, previousRideIndex, i)
				&& (previousRide.RealtimeArrival.HasValue || leg.RealtimeDeparture.HasValue)
				&& previousRide.EffectiveArrival is { } arrival
				&& leg.EffectiveDeparture is { } departure
				&& departure < arrival)
			{
				return new JourneyBlock(JourneyBlockKind.ConnectionBroken, i, leg.From, line);
			}

			previousRide = leg;
			previousRideIndex = i;
		}

		return null;
	}

	/// <summary>
	/// True when the provider ensures the change from the ride at <paramref name="fromLegIndex"/> to the ride at
	/// <paramref name="toLegIndex"/> (the connecting vehicle waits). Legs in between (a footpath) belong to the change.
	/// </summary>
	public static bool IsEnsuredChange(Journey journey, int fromLegIndex, int toLegIndex)
	{
		foreach (JourneyTransfer transfer in journey.Transfers)
		{
			if (transfer.IsEnsured
				&& transfer.PreviousLegIndex is { } previous
				&& transfer.NextLegIndex is { } next
				&& previous >= fromLegIndex
				&& next <= toLegIndex
				&& previous < toLegIndex
				&& next > fromLegIndex)
			{
				return true;
			}
		}

		return false;
	}

	/// <summary>
	/// A walk in the whole minutes the app shows, rounded up: with <see cref="MinutesLeft"/> a change never looks
	/// easier than it is (2:20 on foot between 19:12 and 19:12 is three minutes short, not two).
	/// </summary>
	public static TimeSpan WalkMinutes(TimeSpan walk) => TimeSpan.FromMinutes(Math.Ceiling(walk.TotalMinutes));

	/// <summary>The time left at a change in whole minutes, rounded down; below zero is what is missing.</summary>
	public static TimeSpan MinutesLeft(TimeSpan left) => TimeSpan.FromMinutes(Math.Floor(left.TotalMinutes));

	// ----- Walk pace -----

	/// <summary>Four kilometres an hour, as the VVO reckons at <see cref="WalkingPace.Normal"/> (metres a second).</summary>
	private const double NormalPace = 1.11;

	/// <summary>
	/// How much longer (or shorter) a walk takes at this pace than at <see cref="WalkingPace.Normal"/>, as measured at the
	/// VVO. Every provider is asked at the chosen pace, so the minutes it quotes carry it already.
	/// </summary>
	public static double PaceFactor(WalkingPace pace) =>
		pace switch
		{
			WalkingPace.VerySlow => 1.5,
			WalkingPace.Slow => 1.4,
			WalkingPace.Fast => 0.8,
			WalkingPace.VeryFast => 0.64,
			_ => 1.0
		};

	/// <summary>A way nobody quotes a time for.</summary>
	public static TimeSpan WalkTime(double meters, WalkingPace pace) => TimeSpan.FromSeconds(meters / NormalPace * PaceFactor(pace));
}
