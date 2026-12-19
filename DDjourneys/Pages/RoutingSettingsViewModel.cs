using DDjourneys.Core.Models;
using DDjourneys.Core.Providers;
using DDjourneys.Core.Providers.Abstractions;
using DDjourneys.Localization;
using DDjourneys.Support;

namespace DDjourneys.Pages;

/// <summary>Route preferences: what the planner has to respect on the next search.</summary>
public sealed partial class RoutingSettingsViewModel : DisposableViewModel
{
	private readonly AppSettings _settings;
	private readonly ProviderRegistry _providers;
	private readonly LocalizationService _localization;

	public RoutingSettingsViewModel(AppSettings settings, ProviderRegistry providers)
	{
		ArgumentNullException.ThrowIfNull(settings);
		ArgumentNullException.ThrowIfNull(providers);

		_settings = settings;
		_providers = providers;
		_localization = LocalizationService.Current;

		ListenToLocalization(_localization, OnLocalizationChanged);

		Subscribe(() => _providers.SelectionChanged += OnProviderChanged,
			() => _providers.SelectionChanged -= OnProviderChanged);

		Modes =
			(List<ToggleOption>)
			[
				Mode(ModeFilter.Tram, s => s.Tram),
				Mode(ModeFilter.CityBus, s => s.CityBus),
				Mode(ModeFilter.IntercityBus, s => s.IntercityBus),
				Mode(ModeFilter.SuburbanRailway, s => s.SuburbanRailway),
				Mode(ModeFilter.Train, s => s.Train),
				Mode(ModeFilter.Cableway, s => s.Cableway),
				Mode(ModeFilter.Ferry, s => s.Ferry),
				Mode(ModeFilter.HailedSharedTaxi, s => s.HailedSharedTaxi)];

		Transfers = ChoiceGroup.Of(() => _settings.MaxTransfers, value => _settings.MaxTransfers = value,
			(MaxTransfers.Unlimited, () => Strings.TransfersUnlimited),
			(MaxTransfers.Two, () => Strings.TransfersTwo),
			(MaxTransfers.One, () => Strings.TransfersOne), (MaxTransfers.None, () => Strings.TransfersNone));

		ViaStay = ChoiceGroup.Of<int>(() => Math.Max(1, _settings.ViaMinutes),
			value => _settings.ViaMinutes = value,
			[(1, () => Strings.ViaAny), .. ((int[])[3, 5, 10, 15, 20, 30, 45, 60]).Select(ViaStayChoice)]);

		Pace = ChoiceGroup.Of(() => _settings.WalkingPace, value => _settings.WalkingPace = value,
			(WalkingPace.VerySlow, () => Strings.PaceVerySlow), (WalkingPace.Slow, () => Strings.PaceSlow),
			(WalkingPace.Normal, () => Strings.PaceNormal), (WalkingPace.Fast, () => Strings.PaceFast),
			(WalkingPace.VeryFast, () => Strings.PaceVeryFast));

		Accessibility = ChoiceGroup.Of(() => _settings.Accessibility, value => _settings.Accessibility = value,
			(AccessibilityNeed.None, () => Strings.AccessNone),
			(AccessibilityNeed.Medium, () => Strings.AccessMedium),
			(AccessibilityNeed.High, () => Strings.AccessHigh));

		Optimisation = ChoiceGroup.Of(() => _settings.Optimisation, value => _settings.Optimisation = value,
			(RouteOptimisation.Fastest, () => ExtraStrings.OptFastest),
			(RouteOptimisation.FewestChanges, () => ExtraStrings.OptFewestChanges),
			(RouteOptimisation.LeastWalking, () => ExtraStrings.OptLeastWalking),
			(RouteOptimisation.LowestFare, () => ExtraStrings.OptLowestFare));

		Entrance = ChoiceGroup.Of(() => _settings.Entrance, value => _settings.Entrance = value,
			(EntranceNeed.Any, () => Strings.EntranceAny),
			(EntranceNeed.SmallStep, () => Strings.EntranceSmallStep),
			(EntranceNeed.NoStep, () => Strings.EntranceNoStep));

		Passenger = ChoiceGroup.Of(() => _settings.Passenger, value => _settings.Passenger = value,
			(PassengerCategory.Adult, () => ExtraStrings.PassengerAdult),
			(PassengerCategory.Youth, () => ExtraStrings.PassengerYouth),
			(PassengerCategory.Child, () => ExtraStrings.PassengerChild),
			(PassengerCategory.Senior, () => ExtraStrings.PassengerSenior));

		ExtraCharge = ChoiceGroup.Of(() => _settings.ExtraCharge, value => _settings.ExtraCharge = value,
			(ExtraChargeFilter.Any, () => Strings.ExtraChargeAny),
			(ExtraChargeFilter.None, () => Strings.ExtraChargeNone),
			(ExtraChargeFilter.LocalTraffic, () => Strings.ExtraChargeLocal));

		Walking =
		[
			ToggleOption.Stored(() => Strings.AlternativeStops, () => Strings.AlternativeStopsDescription,
				() => _settings.AlternativeStops, value => _settings.AlternativeStops = value)];

		More =
		[
			ToggleOption.Stored(() => Strings.AvoidStairs, () => Strings.AvoidStairsDescription,
				() => _settings.AvoidStairs, value => _settings.AvoidStairs = value),
			ToggleOption.Stored(() => Strings.AvoidEscalators, () => Strings.AvoidEscalatorsDescription,
				() => _settings.AvoidEscalators, value => _settings.AvoidEscalators = value),
			ToggleOption.Stored(() => Strings.FewestTransfers, () => Strings.FewestTransfersDescription,
				() => _settings.FewestTransfers, value => _settings.FewestTransfers = value)];

		ResetCommand = new Command(Reset);
	}

	public IReadOnlyList<ToggleOption> Modes { get; }

	public ChoiceGroup Transfers { get; }

	/// <summary>How long the journey stays at the stop-over (client-side; every provider).</summary>
	public ChoiceGroup ViaStay { get; }

	/// <summary>A stay at the stop-over with its unit: a bare "3" does not say minutes.</summary>
	private (int, Func<string>) ViaStayChoice(int minutes) => (minutes,
		() => string.Format(System.Globalization.CultureInfo.CurrentCulture, Strings.ViaMinutesValue, minutes));

	public ChoiceGroup Pace { get; }

	public ChoiceGroup Accessibility { get; }

	/// <summary>What the router optimises for (providers with route optimisation).</summary>
	public ChoiceGroup Optimisation { get; }

	/// <summary>Required vehicle entrance.</summary>
	public ChoiceGroup Entrance { get; }

	/// <summary>Who the tickets are for.</summary>
	public ChoiceGroup Passenger { get; }

	/// <summary>Fare supplements to avoid.</summary>
	public ChoiceGroup ExtraCharge { get; }

	/// <summary>Switches for the walking section (below the pace list).</summary>
	public List<ToggleOption> Walking { get; }

	/// <summary>Remaining switches: stairs, escalators, fewest transfers.</summary>
	public List<ToggleOption> More { get; }

	public Command ResetCommand { get; }

	// ----- What the selected provider can do with a preference. A control that would change nothing is not shown. -----

	/// <summary>Walking time to a stop and nearby stops.</summary>
	public bool ShowWalkToStops => _providers.Supports(ProviderCapabilities.WalkToStops);

	/// <summary>Who the tickets are for.</summary>
	public bool ShowPassenger => _providers.Supports(ProviderCapabilities.PassengerFares);

	/// <summary>The tickets section: shown for a provider that quotes fares (the passenger choice only when it quotes by passenger).</summary>
	public bool ShowTickets => _providers.Supports(ProviderCapabilities.Fares);

	/// <summary>Whether the passenger owns a Deutschlandticket (see AppSettings): switches the ticket advice of a journey on.</summary>
	public bool DeutschlandTicket
	{
		get => _settings.HasDeutschlandTicket;

		set
		{
			if (value != _settings.HasDeutschlandTicket)
			{
				_settings.HasDeutschlandTicket = value;

				OnPropertyChanged();
			}
		}
	}

	/// <summary>Fastest, fewest changes, least walking, lowest fare.</summary>
	public bool ShowOptimisation => _providers.Supports(ProviderCapabilities.RouteOptimisation);

	/// <summary>Journeys without fare supplements.</summary>
	public bool ShowExtraCharge => _providers.Supports(ProviderCapabilities.SupplementFilter);

	private void OnProviderChanged(object? sender, string providerId) =>
		OnUi(() =>
		{
			OnPropertyChanged(nameof(ShowWalkToStops));
			OnPropertyChanged(nameof(ShowPassenger));
			OnPropertyChanged(nameof(ShowTickets));
			OnPropertyChanged(nameof(ShowOptimisation));
			OnPropertyChanged(nameof(ShowExtraCharge));
			RefreshAll();
		});

	public const double MaxFootpath = AppSettings.MaxFootpathMinutes;

	public const double MinBikeRadius = Core.Services.BikeFeeder.MinRadiusKm;

	public const double MaxBikeRadius = Core.Services.BikeFeeder.MaxRadiusKm;

	public double FootpathMinutes
	{
		get => _settings.FootpathMinutes;
		set
		{
			int rounded = (int)Math.Round(value);

			if (rounded != _settings.FootpathMinutes)
			{
				_settings.FootpathMinutes = rounded;
			}

			OnPropertyChanged();
			OnPropertyChanged(nameof(FootpathText));
		}
	}

	public string FootpathText => string.Format(Strings.FootpathDescription, _settings.FootpathMinutes);

	/// <summary>The feeder applies to the next search; the radius row appears only while it is on.</summary>
	public bool BikeFeeder
	{
		get => _settings.BikeFeeder;

		set
		{
			if (value != _settings.BikeFeeder)
			{
				_settings.BikeFeeder = value;

				OnPropertyChanged();
				OnPropertyChanged(nameof(ShowBikeRadius));
			}
		}
	}

	/// <summary>The radius row of the feeder: hidden while the feeder is off.</summary>
	public bool ShowBikeRadius => _settings.BikeFeeder;

	public double BikeRadiusKm
	{
		get => _settings.BikeFeederRadiusKm;

		set
		{
			int rounded = (int)Math.Round(value);

			if (rounded != _settings.BikeFeederRadiusKm)
			{
				_settings.BikeFeederRadiusKm = rounded;
			}

			OnPropertyChanged();
			OnPropertyChanged(nameof(BikeRadiusText));
		}
	}

	public string BikeRadiusText => string.Format(Strings.BikeFeederRadiusText, _settings.BikeFeederRadiusKm);

	private ExtrasStrings ExtraStrings => _localization.CurrentStrings.Extras;

	private RoutingStrings Strings => _localization.CurrentStrings.Routing;

	/// <summary>One switch per mode; the last remaining mode cannot be switched off.</summary>
	private ToggleOption Mode(ModeFilter mode, Func<RoutingStrings, string> title) =>
		new(
			() => title(Strings),
			null,
			() => _settings.Modes.HasFlag(mode),
			value =>
			{
				ModeFilter next = value ? _settings.Modes | mode : _settings.Modes & ~mode;

				if (next == ModeFilter.None)
				{
					return false;
				}

				_settings.Modes = next;
				return true;
			});

	private void Reset()
	{
		_settings.ResetRoutingDefaults();
		RefreshAll();
	}

	private void OnLocalizationChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e) =>
		OnUi(RefreshAll);

	private void RefreshAll()
	{
		foreach (ToggleOption option in Modes.Concat(Walking).Concat(More))
		{
			option.Refresh();
		}

		foreach (ChoiceGroup group in (ChoiceGroup[])[Transfers, ViaStay, Pace, Accessibility, Entrance, Optimisation,
			ExtraCharge, Passenger])
		{
			group.Refresh();
		}

		OnPropertyChanged(nameof(FootpathMinutes));
		OnPropertyChanged(nameof(FootpathText));
		OnPropertyChanged(nameof(BikeFeeder));
		OnPropertyChanged(nameof(ShowBikeRadius));
		OnPropertyChanged(nameof(BikeRadiusKm));
		OnPropertyChanged(nameof(BikeRadiusText));
	}
}
