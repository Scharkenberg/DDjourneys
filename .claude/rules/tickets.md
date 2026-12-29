---
paths:
  - "DDjourneys.Core/**/*{Fare,Ticket}*.cs"
  - "DDjourneys/**/*Fare*.cs"
---
# Tickets

- Prices are the provider's, never made up. The VVO quotes a single and a day ticket (`VvoFareMapper`); an answer through a stop lists all its tickets, of which one is `Single`, one `Day`, the rest `Other`. `FareChoice.Preferred` picks the one that cards and shares name; no short-distance ticket for a journey with a change.
- TRIAS quotes tickets for some journeys (seen for one to Pirna). Where it quotes none, `FareBorrower` looks the same connection up at the VVO (original query's places, same lines, first ride within 2 minutes).
- Joined journeys need as few single tickets as possible, never one per ride (`JoinedTickets`). Their validity (1 h, 1.5 h, 2 h, 4 h by zones) is from "VVO-Kleingedrucktes" part B 3.1 of 1 August 2026, not from the API: check it at every tariff change. Back at the ticket's start a new one begins. Zones that no single part spans stay two tickets.
- Advice is one line under the ticket (`TicketAdvisor`), from quoted zones only. Without zone data nothing is claimed. The Deutschlandticket's price is a dated table (`DeutschlandTicketPriceOn`), the only place that knows it.
- Long-distance trains are told by their name (the VVO calls every train `Train`). Every IC between Dresden Hbf, Freiberg and Chemnitz takes the Deutschlandticket (`TakesLocalTickets`, from bahn.de "Nahverkehrsfreigabe"): check it at every timetable change in December.
- Prices that arrive late stand after the timeline.
- Links to buy open only as http(s) (`FareLinks`).
