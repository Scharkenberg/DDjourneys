using DDjourneys.Core.Models;

namespace DDjourneys.Core.Services;

/// <summary>One ticket of a joined journey: the parts it is valid for and what is quoted for them.</summary>
public sealed record JoinedTicket(IReadOnlyList<Journey> Parts, IReadOnlyList<JourneyFare> Fares);

/// <summary>
/// The tickets a joined journey needs, as few as possible. The VVO's single ticket is no ticket per ride: changes and
/// breaks are allowed while it lasts, and how long that is depends on its fare zones (VVO-Kleingedrucktes, part B 3.1,
/// 1 August 2026: 1, 1.5, 2 and 4 hours). So the parts share one while the quoted zones cover them and the time
/// suffices. A journey back to where the ticket began takes a new one: it is good for one direction.
/// </summary>
public static class JoinedTickets
{
	public static IReadOnlyList<JoinedTicket> Of(IReadOnlyList<Journey> parts, Func<Journey, IReadOnlyList<JourneyFare>> fares)
	{
		List<JoinedTicket> tickets = [];

		foreach (Journey part in parts.Where(part => part.Rides.Any()))
		{
			IReadOnlyList<JourneyFare> quoted = fares(part);

			if (tickets.Count > 0
				&& tickets[^1] is var open
				&& Wider(open.Fares, quoted, FareKind.Single) is { } both
				&& !LegAlternatives.SameStop(open.Parts[0].From, part.To)
				&& part.Rides.Last().ScheduledArrival - open.Parts[0].Rides.First().ScheduledDeparture <= ValidityOf(both))
			{
				tickets[^1] = new([.. open.Parts, part], both);
			}
			else
			{
				tickets.Add(new([part], quoted));
			}
		}

		return tickets;
	}

	/// <summary>The day ticket that covers all of them; null when none is quoted with the zones for it.</summary>
	public static JourneyFare? Day(IReadOnlyList<JoinedTicket> tickets)
	{
		IReadOnlyList<JourneyFare>? widest = tickets.Count > 0 ? tickets[0].Fares : null;

		foreach (JoinedTicket ticket in tickets.Skip(1))
		{
			widest = widest is null ? null : Wider(widest, ticket.Fares, FareKind.Day);
		}

		return widest?.FirstOrDefault(fare => fare.Kind == FareKind.Day);
	}

	/// <summary>Those of the two whose ticket is good for the zones of both; null when neither is or no zones are quoted.</summary>
	private static IReadOnlyList<JourneyFare>? Wider(IReadOnlyList<JourneyFare> one, IReadOnlyList<JourneyFare> other, FareKind kind)
	{
		string[] first = ZonesOf(one, kind);
		string[] second = ZonesOf(other, kind);

		return first.Length == 0 || second.Length == 0
			? null
			: !second.Except(first).Any() ? one : !first.Except(second).Any() ? other : null;
	}

	private static string[] ZonesOf(IReadOnlyList<JourneyFare> fares, FareKind kind) =>
		fares.FirstOrDefault(fare => fare.Kind == kind && fare.Price is not null)?.Zones
			?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) ?? [];

	/// <summary>How long a VVO single ticket lasts, by its zones (tariff as of 1 August 2026, "VVO-Kleingedrucktes" part B 3.1).</summary>
	private static TimeSpan ValidityOf(IReadOnlyList<JourneyFare> fares) =>
		TimeSpan.FromMinutes(ZonesOf(fares, FareKind.Single).Length switch { 1 => 60, 2 => 90, 3 => 120, _ => 240 });
}
