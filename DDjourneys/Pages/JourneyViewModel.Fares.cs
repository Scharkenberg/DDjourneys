using DDjourneys.Core.Diagnostics;
using System.Globalization;
using DDjourneys.Controls;
using DDjourneys.Core.Models;
using DDjourneys.Core.Providers.Abstractions;
using DDjourneys.Core.Services;
using DDjourneys.Localization;
using DDjourneys.Support;
using Microsoft.Maui.ApplicationModel.DataTransfer;

namespace DDjourneys.Pages;

public sealed partial class JourneyViewModel
{
	/// <summary>
	/// The tickets as compact rows (the passenger's own ticket first), with what they share said once:
	/// zones and conditions.
	/// </summary>
	private void BuildFares(Journey journey)
	{
		if (journey.Parts is { } parts)
		{
			BuildSectionFares(parts);

			return;
		}

		IReadOnlyList<JourneyFare> quoted = QuotedFares(journey);

		JourneyFare? preferred = FareChoice.Preferred(quoted, _settings.Passenger);

		// What the quoted fares say about the zones, the day ticket and the Deutschlandticket of this journey.
		TicketAdvice advice = TicketAdvisor.Advise(journey, quoted, _settings.Passenger);

		TicketStrings ticket = _localization.CurrentStrings.Ticket;

		// A Deutschlandticket that covers the journey: its quoted fares are already paid for, so they are
		// struck through, their buy buttons are gone and the header says why instead of naming a price.
		bool covered = _settings.HasDeutschlandTicket && advice.Coverage == TicketCoverage.WithinVerbund;

		List<FareRow> fareRows =
			(List<FareRow>)
			[.. quoted.OrderBy(fare => ReferenceEquals(fare, preferred) ? 0 : 1)
				.ThenBy(fare => fare.Kind == FareKind.Single ? 0 : fare.Kind == FareKind.Day ? 2 : 1)
				.ThenBy(fare => fare.Price)
				.Select(fare => RowOf(fare, NameOf(fare), Joined(fare.Description, WhoOf(fare)), ReferenceEquals(fare, preferred), covered))];

		// The BahnCard 25 price is the app's own estimate from the single fare - the provider quotes no
		// conditional prices - so it is labelled as one, never preferred and never offered for buying.
		if (!covered && advice.BahnCard25Estimate is { } estimate)
		{
			fareRows.Add(
				new FareRow
				{
					Owner = this,
					Name = ticket.BahnCard25,
					PriceText = "~" + Format.Price(estimate, advice.SingleCurrency ?? "EUR"),
					Detail = ticket.BahnCardEstimate
				});
		}

		ShowFares(fareRows, quoted,
			covered ? ticket.CoveredShort : preferred is null ? string.Empty : Joined(NameOf(preferred), WhoOf(preferred)) ?? string.Empty,
			!covered && preferred is { Price: { } best } ? Format.Price(best, preferred.Currency) : string.Empty);

		BuildTicketAdvice(advice, covered);
	}

	/// <summary>
	/// The tickets of a joined journey: one per section, because nobody quotes a price for the whole and one ticket may
	/// or may not last over a stopover. The day ticket is named once when it is the same one for every section.
	/// </summary>
	private void BuildSectionFares(IReadOnlyList<Journey> parts)
	{
		TicketStrings ticket = _localization.CurrentStrings.Ticket;

		(Journey Part, IReadOnlyList<JourneyFare> Fares)[] sections =
			[.. parts.Where(part => part.Rides.Any()).Select(part => (part, QuotedFares(part)))];

		bool covered =
			_settings.HasDeutschlandTicket
			&& sections.Length > 0
			&& sections.All(section => TicketAdvisor.Advise(section.Part, section.Fares, _settings.Passenger).Coverage == TicketCoverage.WithinVerbund);

		List<FareRow> rows = [];

		foreach ((Journey part, IReadOnlyList<JourneyFare> fares) in sections)
		{
			if (FareChoice.Preferred(fares, _settings.Passenger) is { } fare)
			{
				Station from = part.Origin ?? part.From;
				Station to = part.Destination ?? part.To;

				rows.Add(
					RowOf(fare, $"{StopLabel.NameFor(from.Name, from.Place)} → {StopLabel.NameFor(to.Name, to.Place)}",
						Joined(NameOf(fare), Joined(fare.Description, WhoOf(fare))), true, covered));
			}
		}

		JourneyFare?[] days = [.. sections.Select(section => section.Fares.FirstOrDefault(fare => fare.Kind == FareKind.Day))];

		if (days.Length > 1 && days[0] is { Price: not null } day && days.All(other => other?.Price == day.Price && other?.Zones == day.Zones))
		{
			rows.Add(RowOf(day, NameOf(day), Joined(day.Description, WhoOf(day)), false, covered));
		}

		ShowFares(rows, (List<JourneyFare>)[.. sections.SelectMany(section => section.Fares)],
			covered ? ticket.CoveredShort : _localization.CurrentStrings.Extras.FaresPerSection, string.Empty);

		// The advice compares the tickets of one journey: it has nothing to say about several.
		TicketAdviceComparison = null;
		TicketAdviceCoverage = null;
		TicketAdviceAmortization = null;
	}

	/// <summary>The journey's own tickets, else the ones borrowed for this very journey.</summary>
	private IReadOnlyList<JourneyFare> QuotedFares(Journey journey) =>
		journey.Fares.Count > 0 ? journey.Fares : _borrowedFares.GetValueOrDefault(journey, []);

	private string NameOf(JourneyFare fare) =>
		fare.Kind switch
		{
			FareKind.Single => _localization.CurrentStrings.Extras.FareSingle,
			FareKind.Day => _localization.CurrentStrings.Extras.FareDay,
			_ => fare.Name
		};

	private string? WhoOf(JourneyFare fare) =>
		fare.Passengers.Count > 0
			? string.Join(", ", fare.Passengers.Select(who => OperatingDaysText.Passenger(who, _localization.CurrentStrings.Extras)))
			: fare.ValidFor;

	private static string? Joined(string? first, string? second) =>
		string.IsNullOrWhiteSpace(first) ? second : string.IsNullOrWhiteSpace(second) ? first : $"{first} · {second}";

	private FareRow RowOf(JourneyFare fare, string name, string? detail, bool preferred, bool covered) =>
		new()
		{
			Owner = this,
			Name = name,
			PriceText = fare.Price is { } price ? Format.Price(price, fare.Currency) : string.Empty,
			Detail = detail,
			IsPreferred = preferred,
			IsStruck = covered,
			Link = covered ? null : FareLinks.For(fare, _providers.SelectedId)
		};

	/// <summary>The rows, the header line, and what the tickets share said once: zones and conditions.</summary>
	private void ShowFares(List<FareRow> rows, IReadOnlyList<JourneyFare> quoted, string name, string price)
	{
		Fares = rows;
		FaresSummaryName = name;
		FaresSummaryPrice = price;

		string zones = string.Join(", ",
			quoted.Select(fare => fare.Zones).Where(text => !string.IsNullOrWhiteSpace(text)).Distinct());

		FaresZonesText = zones.Length > 0 ? $"{_localization.CurrentStrings.Extras.FareZones}: {zones}" : null;

		string notes = string.Join(" ",
			quoted.Select(fare => fare.Notes).Where(text => !string.IsNullOrWhiteSpace(text)).Distinct());

		FaresNotesText = notes.Length > 0 ? notes : null;

		OnPropertyChanged(nameof(FaresToggleDescription));
	}

	/// <summary>
	/// The one wording place of the ticket advice (the JourneyFacts discipline): the numbers of the
	/// <see cref="TicketAdvisor"/> become the sentences of the advice card, in the language of the app.
	/// </summary>
	private void BuildTicketAdvice(TicketAdvice advice, bool covered)
	{
		TicketStrings ticket = _localization.CurrentStrings.Ticket;

		string? zones =
			advice.ZoneCount is not { } count ? null : count == 1
					? ticket.OneZone
					: string.Format(CultureInfo.CurrentCulture, ticket.Zones, count);

		string? single =
			advice.SinglePrice is { } one
				? string.Format(CultureInfo.CurrentCulture, ticket.Single,
					Format.Price(one, advice.SingleCurrency ?? "EUR"))
				: null;

		string? day =
			advice.DayPrice is { } all
				? string.Format(CultureInfo.CurrentCulture, ticket.Day,
					Format.Price(all, advice.DayCurrency ?? "EUR"))
				: null;

		string? comparison =
			covered
				? null
				: string.Join(
						" · ",
						new[] { zones, single, day }.Where(part => !string.IsNullOrWhiteSpace(part))) is { Length: > 0 } parts
					? advice.DayWinsFromRide is { } from
						? $"{parts} – {string.Format(CultureInfo.CurrentCulture, ticket.DayWins, from)}"
						: parts
					: null;

		TicketAdviceComparison = comparison;

		TicketAdviceCoverage =
			!_settings.HasDeutschlandTicket ? null : covered
					? ticket.Covered
					: advice.Coverage == TicketCoverage.LongDistance ? ticket.LongDistance : null;

		TicketAdviceAmortization =
			advice.DeutschlandTicketRides is { } rides
				? string.Format(CultureInfo.CurrentCulture, ticket.Amortize,
					Format.Price(advice.DeutschlandTicketPrice), rides)
				: null;
	}

	/// <summary>
	/// A provider that quotes no tickets still gets a fare card: the same connection is looked up at the VVO
	/// WebAPI (see <see cref="FareBorrower"/>) and its tickets are shown when it is found.
	/// </summary>
	private async Task BorrowFaresAsync(Journey journey)
	{
		_borrowing?.Cancel();

		IReadOnlyList<Journey> pieces = JourneyFollowing.PiecesOf(journey);

		if (!pieces.Any(_fareBorrower.Wants)) return;

		var cancel = new CancellationTokenSource();

		_borrowing = cancel;

		try
		{
			// A joined journey asks section by section, each with its own ends.
			JourneyQuery?[] asked = [_query];

			if (pieces.Count > 1 && _query is { } query) asked = ViaRouting.Sections(ViaRouting.Normalize(query));

			IReadOnlyList<JourneyFare>[] fares =
				await Task.WhenAll(
					pieces.Select(
						(piece, i) => _fareBorrower.Wants(piece)
							? _fareBorrower.BorrowAsync(piece, asked.Length == pieces.Count ? asked[i] : null, cancel.Token)
							: Task.FromResult(piece.Fares)));

			if (fares.All(found => found.Count == 0)
				|| cancel.IsCancellationRequested
				|| IsDisposed
				|| !ReferenceEquals(_journey, journey))
			{
				return;
			}

			Dictionary<Journey, IReadOnlyList<JourneyFare>> borrowed = new(ReferenceEqualityComparer.Instance);

			for (int i = 0; i < pieces.Count; i++)
			{
				borrowed[pieces[i]] = fares[i];
			}

			_borrowedFares = borrowed;

			await MainThread.InvokeOnMainThreadAsync(() => BuildFares(journey));
		}
		catch (OperationCanceledException) { }
		catch (Exception ex)
		{
			DiagnosticLog.Write($"[Fares] borrowing for the journey page failed: {ex.Message}");
		}
	}
}
