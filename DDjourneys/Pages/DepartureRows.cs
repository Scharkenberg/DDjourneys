using DDjourneys.Core.Diagnostics;
using System.Collections.ObjectModel;
using System.Globalization;
using DDjourneys.Controls;
using DDjourneys.Core.Models;
using DDjourneys.Core.Providers;
using DDjourneys.Core.Providers.Abstractions;
using DDjourneys.Core.Services;
using DDjourneys.Localization;
using DDjourneys.Support;
using Location = DDjourneys.Core.Models.Location;

namespace DDjourneys.Pages;

/// <summary>One departure as the monitor lists it.</summary>
public sealed record DepartureRow(
	Departure Departure) : System.ComponentModel.INotifyPropertyChanged
{
	public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;

	/// <summary>The page view model whose commands the row's buttons run (bound directly: no ancestor lookup per row).</summary>
	public DeparturesViewModel? Owner { get; init; }
	public string LineText =>
		string.IsNullOrWhiteSpace(Departure.Line.Name)
			? Format.TransportMode(Departure.Line.Mode)
			: Departure.Line.Name;

	// Once per row: the chip look is bound several times, and the line never changes for a departure.
	public ChipLook Look { get; } = ModeChips.For(Departure.Line.Mode);

	// The "in 5 min" text counts down by itself (Tick): a row whose departure is the same stays the same row.
	// It used to be part of what makes a row "the same", so every row within the hour was built again each minute.
	private string? _in = InTextOf(Departure);

	/// <summary>Brings the countdown up to the clock; only a text that changed is told to the view.</summary>
	public void Tick()
	{
		string? now = InTextOf(Departure);

		if (now == _in)
		{
			return;
		}

		bool had = _in is not null;

		_in = now;

		PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(InText)));
		PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(SubText)));

		if (had != (now is not null))
		{
			PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(HasIn)));
			PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(HasSubText)));
		}
	}

	/// <summary>True when <paramref name="other"/> would look exactly like this row (the row can stay as it is).</summary>
	public bool Shows(DepartureRow other)
	{
		Departure a = Departure;
		Departure b = other.Departure;

		return ReferenceEquals(a, b)
			|| (a.Id == b.Id
				&& a.StopId == b.StopId
				&& a.IsArrival == b.IsArrival
				&& a.Scheduled == b.Scheduled
				&& a.Realtime == b.Realtime
				&& a.Platform == b.Platform
				&& a.PlatformKind == b.PlatformKind
				&& a.State == b.State
				&& a.Occupancy == b.Occupancy
				&& a.Line.Name == b.Line.Name
				&& a.Line.Mode == b.Line.Mode
				&& a.Line.Destination == b.Line.Destination
				&& a.RouteChangeIds.SequenceEqual(b.RouteChangeIds));
	}

	public string Direction =>
		Departure.Line.Destination ?? string.Empty;

	public string TimeText =>
		Format.Time(Departure.Effective);

	public string? DelayText =>
		Departure.IsCancelled
			? null
			: Format.Delay(Departure.Delay);

	public bool HasDelay =>
		DelayText is not null;

	public bool IsEarly =>
		Departure.Delay is { } delay && delay < TimeSpan.Zero;

	/// <summary>"in 5 min" / "now" for what leaves within the hour.</summary>
	public string? InText => _in;

	private static string? InTextOf(Departure departure)
	{
		if (departure.IsCancelled)
		{
			return null;
		}

		double minutes =
			(departure.Effective - Format.Now()).TotalMinutes;

		if (minutes is < -1 or > 60)
		{
			return null;
		}

		TrackingStrings strings =
			LocalizationService.Current.CurrentStrings.Tracking;

		return minutes < 1
			? strings.CourseNow
			: string.Format(
				CultureInfo.CurrentCulture,
				strings.CourseIn,
				(int)Math.Round(minutes));
	}

	public bool HasIn =>
		_in is not null;

	/// <summary>The delay and the countdown under the time, in one caption (one native view instead of two per row).</summary>
	public string? SubText =>
		(DelayText, _in) switch
		{
			({ } delay, { } countdown) => delay + "\n" + countdown,
			({ } delay, null) => delay,
			(null, var countdown) => countdown
		};

	public bool HasSubText =>
		HasDelay || HasIn;

	public string? PlatformText
	{
		get
		{
			if (string.IsNullOrWhiteSpace(Departure.Platform))
			{
				return null;
			}

			TrackingStrings strings =
				LocalizationService.Current.CurrentStrings.Tracking;

			return string.Format(
				CultureInfo.CurrentCulture,
				Departure.PlatformKind == PlatformKind.Railtrack
					? strings.CourseTrack
					: strings.CoursePlatform,
				Departure.Platform);
		}
	}

	public bool HasPlatform =>
		PlatformText is not null;

	public bool IsCancelled =>
		Departure.IsCancelled;

	/// <summary>Cancelled rows are struck through when the "show cancelled" toggle lets them through.</summary>
	public TextDecorations TextDecorations =>
		Departure.IsCancelled
			? TextDecorations.Strikethrough
			: TextDecorations.None;

	private static string CancelledText =>
		LocalizationService.Current.CurrentStrings.Departures.Cancelled;

	public OccupancyLevel Occupancy =>
		Departure.Occupancy;

	public bool HasOccupancy =>
		Occupancy != OccupancyLevel.Unknown;

	public bool HasChanges =>
		Departure.HasRouteChanges;

	public string Description =>
		$"{LineText} {Direction}, {TimeText}"
		+ (DelayText is { } delay ? $", {delay}" : string.Empty)
		+ (IsCancelled ? $", {CancelledText}" : string.Empty);
}


/// <summary>One next departure of a nearby row: the line chip and how far away it leaves.</summary>
public sealed record NearbyPreview(Departure Departure)
{
	public string LineText =>
		string.IsNullOrWhiteSpace(Departure.Line.Name)
			? Format.TransportMode(Departure.Line.Mode)
			: Departure.Line.Name;

	public ChipLook Look =>
		ModeChips.For(Departure.Line.Mode);

	/// <summary>"3′" — the minutes until it leaves ("now" when it is this minute; ceil, never 0′).</summary>
	public string TimeText
	{
		get
		{
			DeparturesStrings strings =
				LocalizationService.Current.CurrentStrings.Departures;

			double minutes =
				(Departure.Effective - Format.Now()).TotalMinutes;

			return minutes < 1
				? strings.NowShort
				: string.Format(
					CultureInfo.CurrentCulture,
					strings.InMinutesShort,
					(int)Math.Ceiling(minutes));
		}
	}
}

/// <summary>A stop near the passenger, with the next departures it previews (loaded one row at a time).</summary>
public sealed partial class NearbyRow(
	NearbyStop nearby) : ObservableObject
{
	/// <summary>The page view model whose commands the row's buttons run (bound directly: no ancestor lookup per row).</summary>
	public DeparturesViewModel? Owner { get; init; }

	public NearbyStop Nearby =>
		nearby;

	public Location Stop =>
		nearby.Stop;

	public string Name =>
		nearby.Stop.Name;

	public string? Place =>
		StopLabel.PlaceFor(
			nearby.Stop.Name,
			nearby.Stop.Place);

	public string DistanceText =>
		string.Format(
			CultureInfo.CurrentCulture,
			LocalizationService.Current.CurrentStrings.Departures.Metres,
			nearby.DistanceMeters);

	/// <summary>Up to three next departures, once the row's board has arrived (one request per row, staggered).</summary>
	public IReadOnlyList<NearbyPreview> Preview
	{
		get;

		private set
		{
			if (SetProperty(ref field, value))
			{
				OnPropertyChanged(nameof(HasPreview));
				OnPropertyChanged(nameof(ShownPreview));
			}
		}
	} = [];

	/// <summary>The row's board has arrived: its next departures (fed by the page's staggered loader).</summary>
	public void Adopt(IReadOnlyList<NearbyPreview> departures) =>
			Preview = departures;

	public bool HasPreview =>
		Preview.Count > 0;

	/// <summary>Collapsed shows one departure; expanded up to three.</summary>
	public bool IsExpanded
	{
		get;

		set
		{
			if (SetProperty(ref field, value))
			{
				OnPropertyChanged(nameof(ShownPreview));
			}
		}
	}

	public IReadOnlyList<NearbyPreview> ShownPreview =>
		(List<NearbyPreview>)[.. Preview.Take(IsExpanded ? 3 : 1)];
}


/// <summary>
/// A line that serves the chosen stop. Carries the watch state of B4: the star beside the row watches the line
/// for disruptions (<see cref="Support.WatchedLines"/>, provider-scoped).
/// </summary>
public sealed partial class StopLineRow(
	StopLine line) : ObservableObject
{
	/// <summary>The page view model whose commands the row's buttons run (bound directly: no ancestor lookup per row).</summary>
	public DeparturesViewModel? Owner { get; init; }

	public StopLine Line =>
		line;

	public string LineText =>
		line.Name;

	public ChipLook Look =>
		ModeChips.For(line.Mode);

	public string DirectionsText =>
		string.Join(
			"\n",
			line.Directions.Select(direction => direction.Name));

	public bool HasChanges =>
		line.RouteChangeIds.Count > 0;

	/// <summary>Whether the passenger watches this line for disruptions (the star is filled then).</summary>
	public bool IsWatched
	{
		get;

		set
		{
			if (SetProperty(ref field, value))
			{
				OnPropertyChanged(nameof(WatchStar));
				OnPropertyChanged(nameof(WatchDescription));
			}
		}
	}

	public IconGlyph WatchStar =>
		IsWatched ? IconGlyph.StarFilled : IconGlyph.Star;

	/// <summary>"Watch line 11" / "Stop watching line 11": what the star says to a screen reader.</summary>
	public string WatchDescription =>
		string.Format(
			CultureInfo.CurrentCulture,
			IsWatched
				? LocalizationService.Current.CurrentStrings.WatchedLines.UnwatchLine
				: LocalizationService.Current.CurrentStrings.WatchedLines.WatchLine,
			LineText);
}



/// <summary>One line of the filter chip row above the board: a tap toggles it, a long press keeps only it.</summary>
public sealed partial class LineFilterChip(
	string name,
	string key,
	Action<LineFilterChip> toggle,
	Action<LineFilterChip> only) : ObservableObject
{
	// Windows raises the tap on release even after a long press (Android's detector does not): the tap that ends
	// a long press is not a toggle.
	private long? _heldAt;

	/// <summary>Own commands: rows of a list never look their page up through a relative source.</summary>
	public Command ToggleCommand =>
		field ??= new Command(
			() =>
			{
				if (_heldAt is { } heldAt && Environment.TickCount64 - heldAt < 3000)
				{
					_heldAt = null;

					return;
				}

				toggle(this);
			});

	public Command OnlyCommand =>
		field ??= new Command(
			() =>
			{
				_heldAt = OperatingSystem.IsWindows() ? Environment.TickCount64 : null;
				only(this);
			});

	public string Name =>
		name;

	/// <summary>The line's key in the filter (<see cref="BoardFilter.LineKey"/>).</summary>
	public string Key =>
		key;

	/// <summary>"Line 11": what the chip says to a screen reader.</summary>
	public string Description =>
		string.Format(
			CultureInfo.CurrentCulture,
			LocalizationService.Current.CurrentStrings.Departures.LineChipDescription,
			name);

	public bool IsSelected
	{
		get;

		set => SetProperty(ref field, value);
	}
}


/// <summary>One platform with its accessibility data (Dresden open data).</summary>
public sealed record AccessRow(
	StopAccessibility Data)
{
	private static string? Line(string format, string? value) =>
		string.IsNullOrWhiteSpace(value)
			? null
			: string.Format(CultureInfo.CurrentCulture, format, value);

	public string Title =>
		Line(
			LocalizationService.Current.CurrentStrings.Extras.AccessPlatform,
			Data.Platform)
		?? Data.StopName;

	/// <summary>The remaining facts, one per line.</summary>
	public string Details
	{
		get
		{
			ExtrasStrings strings =
				LocalizationService.Current.CurrentStrings.Extras;

			return string.Join(
				"\n",
				new[]
				{
					Line(strings.AccessBoarding, Data.Boarding),
					Line(strings.AccessKerb, Data.KerbHeight),
					Line(strings.AccessWidth, Data.Width),
					Line(strings.AccessTactile, Data.TactileGuidance),
					Line(strings.AccessAudio, Data.AudioAnnouncements)
				}
				.Where(line => line is not null));
		}
	}
}


/// <summary>A DVB service point near the stop or the passenger.</summary>
public sealed record ServicePointRow(
	ServicePoint Point)
{
	/// <summary>The page view model whose commands the row's buttons run (bound directly: no ancestor lookup per row).</summary>
	public DeparturesViewModel? Owner { get; init; }

	public string Name =>
		Point.Name;

	public string Details =>
		string.Join(
			"\n",
			Point.Details
				.Take(4)
				.Select(detail => detail.Value));

	public bool HasDetails =>
		Details.Length > 0;

	public string DistanceText =>
		string.Format(
			CultureInfo.CurrentCulture,
			LocalizationService.Current.CurrentStrings.Departures.Metres,
			Point.DistanceMeters);
}
