using DDjourneys.Core.Providers;
using DDjourneys.Core.Providers.Abstractions;
using DDjourneys.Localization;
using DDjourneys.Support;

namespace DDjourneys.Pages;

/// <summary>One provider as the list shows it.</summary>
public sealed partial class ProviderRow(
	ProviderInfo info,
	IReadOnlyList<string> capabilities,
	Command select) : ObservableObject
{
	public ProviderInfo Info { get; } = info;

	public string Name => Info.Name;

	public bool IsExperimental => Info.IsExperimental;

	private static string ExperimentalText =>
		LocalizationService.Current.CurrentStrings.Provider.Experimental;

	public string FullName => Info.FullName;

	public string Coverage => Info.Coverage;

	/// <summary>Localized labels of what the provider supports.</summary>
	public IReadOnlyList<string> Capabilities { get; } = capabilities;

	public bool IsSelected
	{
		get;
		internal set
		{
			if (SetProperty(ref field, value))
			{
				OnPropertyChanged(nameof(IsNotSelected));
			}
		}
	}

	public bool IsNotSelected =>
		!IsSelected;

	public Command SelectCommand { get; } = select;

	/// <summary>A hairline above every row but the first of its card.</summary>
	public bool HasDivider { get; init; }

	/// <summary>The details (coverage, what the provider supports, the button to use it) are shown.</summary>
	public bool IsExpanded
	{
		get;
		set
		{
			if (SetProperty(ref field, value))
			{
				OnPropertyChanged(nameof(ChevronRotation));
				OnPropertyChanged(nameof(ShownCapabilities));
			}
		}
	}

	/// <summary>The capability chips, bound only while the details are open (a folded row builds none).</summary>
	public IReadOnlyList<string> ShownCapabilities =>
		IsExpanded ? Capabilities : [];

	public double ChevronRotation =>
		IsExpanded
			? 180
			: 0;

	public Command ToggleCommand => field ??= new Command(() => IsExpanded = !IsExpanded);

	public string UseText =>
		LocalizationService.Current.CurrentStrings.Provider.Use;

	public string InUseText =>
		LocalizationService.Current.CurrentStrings.Provider.InUse;

	public string Description =>
		Info.IsExperimental
			? $"{Info.Name}, {ExperimentalText}, {Info.FullName}, {Info.Coverage}"
			: $"{Info.Name}, {Info.FullName}, {Info.Coverage}";
}


/// <summary>Providers of one region (one heading, one card).</summary>
public sealed record ProviderGroup(
	string Region,
	IReadOnlyList<ProviderRow> Rows);


/// <summary>Provider picker. Lists whatever the registry holds, grouped by region, so new providers need no UI work.</summary>
public sealed partial class ProvidersViewModel : DisposableViewModel
{
	private static readonly (ProviderCapabilities Flag, Func<IUiStrings, string> Label)[] Labels =
	[
		(ProviderCapabilities.Journeys, s => s.Provider.CapJourneys),
		(ProviderCapabilities.Places, s => s.Provider.CapPlaces),
		(ProviderCapabilities.Continuation, s => s.Provider.CapContinuation),
		(ProviderCapabilities.RoutingPreferences, s => s.Provider.CapRouting),
		(ProviderCapabilities.Platforms, s => s.Provider.CapPlatforms),
		(ProviderCapabilities.Occupancy, s => s.Provider.CapOccupancy),
		(ProviderCapabilities.Tracking, s => s.Provider.CapTracking),
		(ProviderCapabilities.Departures, s => s.Provider.CapDepartures),
		(ProviderCapabilities.Disruptions, s => s.Provider.CapDisruptions),
		(ProviderCapabilities.NetworkInfo, s => s.Provider.CapNetwork),
		(ProviderCapabilities.JourneyExtras, s => s.Provider.CapExtras),
		(ProviderCapabilities.LiveVehicles, s => s.Extras.CapLive),
		(ProviderCapabilities.OpenData, s => s.Extras.CapOpenData),
		(ProviderCapabilities.Fares, s => s.Extras.CapFares),
		(ProviderCapabilities.RouteOptimisation, s => s.Extras.CapOptimisation)
	];

	private readonly ProviderRegistry _registry;
	private readonly LocalizationService _localization;

	public ProvidersViewModel(ProviderRegistry registry)
	{
		ArgumentNullException.ThrowIfNull(registry);

		_registry = registry;
		_localization = LocalizationService.Current;

		ListenToLocalization(_localization, OnLocalizationChanged);

		Build();
	}

	public IReadOnlyList<ProviderGroup> Groups
	{
		get;
		private set =>
			SetProperty(
				ref field,
				value);
	} = [];

	private void Select(ProviderRow row)
	{
		_registry.Select(row.Info.Id);
		RefreshSelection();
	}

	private void Build()
	{
		IUiStrings strings =
			_localization.CurrentStrings;

		Groups =
			(List<ProviderGroup>)
			[.. _registry.Providers
				.GroupBy(provider => provider.Region)
				.Select(
					group => new ProviderGroup(
						group.Key,
						(List<ProviderRow>)
						[.. group.Select(
							(provider, index) =>
							{
								ProviderRow? row = null;

								row =
									new ProviderRow(
										provider,
										(List<string>)
										[.. Labels
											.Where(label => provider.Supports(label.Flag))
											.Select(label => label.Label(strings))],
										new Command(() => Select(row!)))
									{
										HasDivider = index > 0
									};

								return row;
							})]))];

		RefreshSelection();
	}

	private void RefreshSelection()
	{
		foreach (ProviderRow row in Groups.SelectMany(group => group.Rows))
		{
			row.IsSelected =
				string.Equals(
					row.Info.Id,
					_registry.SelectedId,
					StringComparison.OrdinalIgnoreCase);
		}
	}

	private void OnLocalizationChanged(
		object? sender,
		System.ComponentModel.PropertyChangedEventArgs e) =>
		MainThread.BeginInvokeOnMainThread(
			() =>
			{
				if (!IsDisposed)
				{
					Build();
				}
			});
}
