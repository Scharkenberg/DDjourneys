using DDjourneys.Core.Diagnostics;
using System.Collections.ObjectModel;
using System.Globalization;
using DDjourneys.Contract;
using DDjourneys.Controls;
using DDjourneys.Core.Models;
using DDjourneys.Core.Providers;
using DDjourneys.Core.Providers.Abstractions;
using DDjourneys.Core.Services;
using DDjourneys.Core.Tracking;
using DDjourneys.Localization;
using DDjourneys.Support;
using DDjourneys.Support.Sharing;
using Microsoft.Maui.ApplicationModel.DataTransfer;

namespace DDjourneys.Pages;

public sealed partial class JourneyViewModel
{
	/// <summary>
	/// The tickets as compact rows (the passenger's own ticket first), with what they share said once:
	/// zones and conditions.
	/// </summary>
	private void BuildFares(
		Journey journey)
	{
		ExtrasStrings strings =
			_localization.CurrentStrings.Extras;

		// The journey's own tickets, else the ones borrowed for this very journey.
		IReadOnlyList<JourneyFare> quoted =
			journey.Fares.Count > 0
				? journey.Fares
				: _borrowedFares is { } borrowed && ReferenceEquals(borrowed.Journey, journey)
					? borrowed.Fares
					: journey.Fares;

		JourneyFare? preferred =
			FareChoice.Preferred(
				quoted,
				_settings.Passenger);

		string NameOf(
			JourneyFare fare) =>
			fare.Kind switch
			{
				FareKind.Single => strings.FareSingle,
				FareKind.Day => strings.FareDay,
				_ => fare.Name
			};

		string? WhoOf(
			JourneyFare fare) =>
			fare.Passengers.Count > 0
				? string.Join(
					", ",
					fare.Passengers
						.Select(
							who => OperatingDaysText.Passenger(
								who,
								strings)))
				: fare.ValidFor;

		// What the quoted fares say about the zones, the day ticket and the Deutschlandticket of this journey.
		TicketAdvice advice =
			TicketAdvisor.Advise(
				journey,
				quoted,
				_settings.Passenger);

		TicketStrings ticket =
			_localization.CurrentStrings.Ticket;

		// A Deutschlandticket that covers the journey: its quoted fares are already paid for, so they are
		// struck through, their buy buttons are gone and the header says why instead of naming a price.
		bool covered =
			_settings.HasDeutschlandTicket
			&& advice.Coverage == TicketCoverage.WithinVerbund;

		List<FareRow> fareRows =
			(List<FareRow>)
			[.. quoted
				.OrderBy(
					fare => ReferenceEquals(fare, preferred)
						? 0
						: 1)
				.ThenBy(
					fare => fare.Kind == FareKind.Single
						? 0
						: fare.Kind == FareKind.Day
							? 2
							: 1)
				.ThenBy(
					fare => fare.Price)
				.Select(
					fare => new FareRow
					{
						Owner = this,
						Name =
							NameOf(
								fare),

						PriceText =
							fare.Price is { } price
								? Format.Price(
									price,
									fare.Currency)
								: string.Empty,

						Detail =
							string.Join(
								" · ",
								new[]
								{
									fare.Description,
									WhoOf(
										fare)
								}.Where(
									part => !string.IsNullOrWhiteSpace(
										part))) is { Length: > 0 } detail
								? detail
								: null,

						IsPreferred =
							ReferenceEquals(
								fare,
								preferred),

						IsStruck = covered,

						Link =
							covered
								? null
								: FareLinks.For(
									fare,
									_providers.SelectedId)
					})];

		// The BahnCard 25 price is the app's own estimate from the single fare - the provider quotes no
		// conditional prices - so it is labelled as one, never preferred and never offered for buying.
		if (!covered
			&& advice.BahnCard25Estimate is { } estimate)
		{
			fareRows.Add(
				new FareRow
				{
					Owner = this,
					Name = ticket.BahnCard25,

					PriceText =
						"~" + Format.Price(
							estimate,
							advice.SingleCurrency ?? "EUR"),

					Detail = ticket.BahnCardEstimate
				});
		}

		Fares = fareRows;

		FaresSummaryName =
			covered
				? ticket.CoveredShort
				: preferred is null
				? string.Empty
				: string.Join(
					" · ",
					new[]
					{
						NameOf(
							preferred),
						WhoOf(
							preferred)
					}.Where(
						part => !string.IsNullOrWhiteSpace(
							part)));

		FaresSummaryPrice =
			covered
				? string.Empty
				: preferred is { Price: { } best }
				? Format.Price(
					best,
					preferred.Currency)
				: string.Empty;

		string zones =
			string.Join(
				", ",
				quoted
					.Select(
						fare => fare.Zones)
					.Where(
						text => !string.IsNullOrWhiteSpace(
							text))
					.Distinct());

		FaresZonesText =
			zones.Length > 0
				? $"{strings.FareZones}: {zones}"
				: null;

		string notes =
			string.Join(
				" ",
				quoted
					.Select(
						fare => fare.Notes)
					.Where(
						text => !string.IsNullOrWhiteSpace(
							text))
					.Distinct());

		FaresNotesText =
			notes.Length > 0
				? notes
				: null;

		BuildTicketAdvice(
			advice,
			covered);

		OnPropertyChanged(
			nameof(FaresToggleDescription));
	}


	/// <summary>
	/// The one wording place of the ticket advice (the JourneyFacts discipline): the numbers of the
	/// <see cref="TicketAdvisor"/> become the sentences of the advice card, in the language of the app.
	/// </summary>
	private void BuildTicketAdvice(
		TicketAdvice advice,
		bool covered)
	{
		TicketStrings ticket =
			_localization.CurrentStrings.Ticket;

		string? zones =
			advice.ZoneCount is not { } count
				? null
				: count == 1
					? ticket.OneZone
					: string.Format(
						CultureInfo.CurrentCulture,
						ticket.Zones,
						count);

		string? single =
			advice.SinglePrice is { } one
				? string.Format(
						CultureInfo.CurrentCulture,
						ticket.Single,
						Format.Price(
							one,
							advice.SingleCurrency ?? "EUR"))
				: null;

		string? day =
			advice.DayPrice is { } all
				? string.Format(
						CultureInfo.CurrentCulture,
						ticket.Day,
						Format.Price(
							all,
							advice.DayCurrency ?? "EUR"))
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
			!_settings.HasDeutschlandTicket
				? null
				: covered
					? ticket.Covered
					: advice.Coverage == TicketCoverage.LongDistance
						? ticket.LongDistance
						: null;

		TicketAdviceAmortization =
			advice.DeutschlandTicketRides is { } rides
				? string.Format(
						CultureInfo.CurrentCulture,
						ticket.Amortize,
						Format.Price(TicketAdvisor.DeutschlandTicketPrice),
						rides)
				: null;
	}


	/// <summary>
	/// A provider that quotes no tickets still gets a fare card: the same connection is looked up at the VVO
	/// WebAPI (see <see cref="FareBorrower"/>) and its tickets are shown when it is found.
	/// </summary>
	private async Task BorrowFaresAsync(Journey journey)
	{
		_borrowing?.Cancel();

		if (!_fareBorrower.Wants(journey))
		{
			return;
		}

		var cancel = new CancellationTokenSource();

		_borrowing = cancel;

		try
		{
			IReadOnlyList<JourneyFare> fares = await _fareBorrower.BorrowAsync(journey, _query, cancel.Token);

			if (fares.Count == 0
				|| cancel.IsCancellationRequested
				|| IsDisposed
				|| !ReferenceEquals(_journey, journey))
			{
				return;
			}

			_borrowedFares = (journey, fares);

			await MainThread.InvokeOnMainThreadAsync(() => BuildFares(journey));
		}
		catch (OperationCanceledException)
		{
		}
		catch (Exception ex)
		{
			DiagnosticLog.Write($"[Fares] borrowing for the journey page failed: {ex.Message}");
		}
	}
}
