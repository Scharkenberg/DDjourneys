using System.Globalization;
using System.Text.RegularExpressions;
using DDjourneys.Core.Models;
using DDjourneys.Localization;

namespace DDjourneys.Support;

/// <summary>
/// The single path for every user-visible time, duration,
/// delay and transport-mode string.
/// Timezone handling lives here and nowhere else.
/// </summary>
public static partial class Format
{
	private static TimeZoneInfo Zone => ProviderTime.Zone;

	/// <summary>
	/// The current moment with the provider-zone offset (Europe/Berlin), to the second. The one clock
	/// for "is it active now", "is it today" and search times; never use the device's local zone.
	/// </summary>
	public static DateTimeOffset Now() => TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, Zone);

	/// <summary>Current wall-clock time in the provider zone (Europe/Berlin), floored to the minute.</summary>
	public static DateTime NowLocal()
	{
		DateTime n = TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, Zone).DateTime;

		return new DateTime(n.Year, n.Month, n.Day, n.Hour, n.Minute, 0, DateTimeKind.Unspecified);
	}

	/// <summary>
	/// Provider-zone wall-clock time of a moment.
	/// Used for relative day labels.
	/// </summary>
	public static DateTime ToWall(DateTimeOffset value) => TimeZoneInfo.ConvertTime(value, Zone).DateTime;

	/// <summary>
	/// Converts a provider-zone wall-clock time to an offset time.
	/// Handles DST gaps and overlaps.
	/// </summary>
	public static DateTimeOffset ToOffset(DateTime wallClock)
	{
		DateTime local = DateTime.SpecifyKind(wallClock, DateTimeKind.Unspecified);

		if (Zone.IsInvalidTime(local))
		{
			local = local.AddHours(1);
		}

		TimeSpan offset =
			Zone.IsAmbiguousTime(local)
				? Zone.GetAmbiguousTimeOffsets(local).Max()
				: Zone.GetUtcOffset(local);

		return new DateTimeOffset(local, offset);
	}

	/// <summary>
	/// Localized "Today", "Tomorrow" or calendar date relative
	/// to the provider-zone today.
	/// </summary>
	public static string DayLabel(DateTime day)
	{
		int diff = (day.Date - NowLocal().Date).Days;

		IUiStrings strings = LocalizationService.Current.CurrentStrings;

		return diff switch
		{
			0 => strings.Common.Today,
			1 => strings.Common.Tomorrow,
			_ => day.ToString(DayPattern(brief: true), CultureInfo.CurrentCulture)
		};
	}

	/// <summary>"Thursday, December 24", "Donnerstag, 24. Dezember".</summary>
	public static string LongDay(DateTimeOffset value) =>
		ToWall(value).ToString(DayPattern(brief: false), CultureInfo.CurrentCulture);

	/// <summary>Weekday, day and month in the order (and with the dots) of the current culture.</summary>
	public static string DayPattern(bool brief)
	{
		string pattern = CultureInfo.CurrentCulture.DateTimeFormat.MonthDayPattern;

		return brief ? $"ddd, {pattern.Replace("MMMM", "MMM")}" : $"dddd, {pattern}";
	}

	/// <summary>Returns the localized passenger-visible name of a transport mode.</summary>
	public static string TransportMode(TransitMode mode)
	{
		TransportStrings strings = LocalizationService.Current.CurrentStrings.Transport;

		return mode switch
		{
			TransitMode.Walk => strings.Walk,
			TransitMode.Bus => strings.Bus,
			TransitMode.Tram => strings.Tram,
			TransitMode.Subway => strings.Subway,
			TransitMode.SuburbanRail => strings.SuburbanRail,
			TransitMode.RegionalTrain => strings.RegionalTrain,
			TransitMode.LongDistanceTrain => strings.LongDistanceTrain,
			TransitMode.Ferry => strings.Ferry,
			TransitMode.CableCar => strings.CableCar,
			TransitMode.Taxi => strings.Taxi,
			TransitMode.OnDemand => strings.OnDemand,
			TransitMode.Bike => strings.Bike,
			_ => LocalizationService.Current.CurrentStrings.Common.Unknown
		};
	}

	/// <summary>Null-safe time; "–" when the provider gave none.</summary>
	public static string TimeOrDash(DateTimeOffset? value) =>
		value is { } v && v != default ? Time(v) : "\u2013";

	/// <summary>Null-safe duration between two moments; "–" when either is unknown.</summary>
	public static string Duration(DateTimeOffset? start, DateTimeOffset? end) =>
		start is { } a && end is { } b && a != default && b != default ? Duration(b - a) : "\u2013";

	/// <summary>
	/// A name may break behind its hyphens and, in large text, before "straße" or "platz": where one word is wider than
	/// its place Android breaks it anywhere ("Gret-Palucca-Straß/e").
	/// </summary>
	public static string Breakable(string? name)
	{
		if (string.IsNullOrEmpty(name)) return string.Empty;

		string text = name.Replace("-", "-\u200B", StringComparison.Ordinal);

		return IsLargeText ? LastPart.Replace(text, "\u200B") : text;
	}

	[GeneratedRegex(@"(?<=\p{L}{3})(?=(straße|platz|brücke|bahnhof|friedhof|siedlung)\b)")]
	private static partial Regex LastPart { get; }

	public static string Time(DateTimeOffset value) =>
		TimeZoneInfo.ConvertTime(value, Zone).ToString("HH:mm", CultureInfo.CurrentCulture);

	/// <summary>
	/// A counted word: "1 line|{0} lines", or for Czech one, two to four, and more: "1 linka|{0} linky|{0} linek".
	/// </summary>
	public static string Count(string forms, int count)
	{
		string[] form = forms.Split('|');
		int at = count == 1 ? 0 : form.Length > 2 && count is >= 2 and <= 4 ? 1 : form.Length - 1;

		return string.Format(CultureInfo.CurrentCulture, form[at], count);
	}

	/// <summary>When something was fetched: "14:02", with its day when that was not today.</summary>
	public static string Stamp(DateTimeOffset value) =>
		ToWall(value) is var wall && wall.Date == NowLocal().Date ? Time(value) : $"{DayLabel(wall)} {Time(value)}";

	/// <summary>"2,70 €": amount in the current culture, the currency as its symbol when it is a known one; never broken between the two.</summary>
	public static string Price(decimal amount, string? currency = "EUR")
	{
		string symbol =
			currency?.ToUpperInvariant() switch
			{
				null or "" or "EUR" => "\u20ac",
				"USD" => "$",
				"GBP" => "\u00a3",
				"CHF" => "CHF",
				var other => other
			};

		return string.Format(CultureInfo.CurrentCulture, "{0:N2}\u00a0{1}", amount, symbol);
	}

	public static string Duration(TimeSpan value)
	{
		int minutes = Math.Max(0, (int)Math.Round(value.TotalMinutes));

		return minutes >= 60 ? $"{minutes / 60} h {minutes % 60:00} min" : $"{minutes} min";
	}

	/// <summary>
	/// The time at a change: "3 min spare" once the walk is taken off (or there is none), else "9 min wait" - what is left
	/// of it after the walk nobody knows. A walk longer than the time there is reads "1 min too short".
	/// </summary>
	public static string Wait(TimeSpan wait, bool spare, JourneyStrings strings) =>
		wait < TimeSpan.Zero
			? $"{Duration(-wait)} {strings.TooShort}"
			: wait < TimeSpan.FromMinutes(1)
			? strings.ImmediateChange
			: $"{Duration(wait)} {(spare ? strings.ToChange : strings.Wait)}";

	/// <summary>"Direct", "2 transfers", or "Walk" without a ride.</summary>
	public static string Transfers(Journey journey, JourneyStrings strings) =>
		!journey.Rides.Any() ? strings.Walk : journey.TransferCount switch
		{
			0 => strings.Direct,
			int count => Count(strings.MultipleTransfers, count)
		};

	/// <summary>
	/// "+3" for late, "−1" for early, null when on time or unknown.
	/// A delay is always minutes, so the unit is not said.
	/// </summary>
	public static string? DelayAlone(TimeSpan? value, bool onTime = false)
	{
		if (value is not { } delay) return null;

		int minutes = (int)Math.Round(delay.TotalMinutes);

		return minutes switch
		{
			0 => onTime ? "+0" : null,
			> 0 => $"+{minutes}",
			_ => $"\u2212{-minutes}"
		};
	}

	/// <summary>
	/// The note behind a time: "19:01 (+2)". The time shown is always the one that is expected NOW, the note says
	/// how far that is from the timetable - in parentheses, so nobody adds it to the time:
	/// "does 18:57 +3 mean it leaves at 19:00?"). <paramref name="onTime"/>: live data without a delay reads "(+0)",
	/// so "on time" and "no live data" (nothing) can be told apart.
	/// </summary>
	public static string? Delay(TimeSpan? value, bool onTime = false) =>
		DelayAlone(value, onTime) is { } delay ? $"({delay})" : null;

	/// <summary>Early or on time (less than half a minute late): the note wears the good colour.</summary>
	public static bool IsOnTime(TimeSpan? delay) => delay is { } value && value < TimeSpan.FromSeconds(30);

	/// <summary>Room for the longest time with its note, "16:08 (+12)", at the text size of the app and the system.</summary>
	public static double TimeWidth => 78 * Theme.TextFactor * Math.Max(1, SystemAccessibility.TextScale);

	/// <summary>Text so large that beside a time with its note only half a name fits.</summary>
	public static bool IsLargeText => Theme.TextFactor * SystemAccessibility.TextScale > 1.1;
}