using CommunityToolkit.Maui.Alerts;
using System.Globalization;
using DDjourneys.Core.Diagnostics;
using DDjourneys.Core.Mapping;
using DDjourneys.Core.Providers;
using DDjourneys.Core.Providers.Abstractions;
using DDjourneys.Localization;
using DDjourneys.Support;

namespace DDjourneys.Pages;

/// <summary>Thin, two-way view over <see cref="AppSettings"/>. Persisting is AppSettings' job.</summary>
public sealed partial class SettingsViewModel : DisposableViewModel
{
	private readonly AppSettings _settings;
	private readonly LocalizationService _localization;

	private readonly ProviderRegistry _providers;
	private readonly CityTilesStore _cityTiles;
	private readonly NetworkMapStore _networkMaps;

	public SettingsViewModel(AppSettings settings, ProviderRegistry providers, CityTilesStore cityTiles, NetworkMapStore networkMaps)
	{
		_settings = settings;
		_providers = providers;
		_cityTiles = cityTiles;
		_networkMaps = networkMaps;
		_localization = LocalizationService.Current;

		ListenToLocalization(_localization, RefreshLocalizedProperties);

		Languages = ChoiceGroup.Of<string>(() => _localization.LanguageCode, SelectLanguage,
			[.. _localization.AvailableLanguages.Select(pack => (pack.Code, (Func<string>)(() => pack.DisplayName)))]);
		ResetCommand = new AsyncCommand(ResetAsync);
		ShareLogCommand = new AsyncCommand(ShareLogAsync);
		ClearLogCommand = new Command(ClearLog);
		CopyInterfacesCommand = new AsyncCommand(CopyInterfacesAsync);
		SaveMapKeyCommand = new Command(SaveMapKey, () => MapKeyChanged);
		SelectMapEngineCommand = new Command<string>(SelectMapEngine);
		DownloadCityTilesCommand = new AsyncCommand(DownloadCityTilesAsync);
		StopCityTilesCommand = new Command(() => _cityTilesCancellation?.Cancel());
		RemoveCityTilesCommand = new AsyncCommand(RemoveCityTilesAsync);

		_mapKeyDraft = _settings.MapApiKey;

		Subscribe(() => MapAvailability.Changed += OnMapAvailabilityChanged,
			() => MapAvailability.Changed -= OnMapAvailabilityChanged);

		// Beside the page that changes them the rows stay in view.
		Subscribe(() => Theme.Changed += OnThemeChanged, () => Theme.Changed -= OnThemeChanged);
		Subscribe(() => _providers.SelectionChanged += OnProviderChanged, () => _providers.SelectionChanged -= OnProviderChanged);
	}

	private string _mapKeyDraft;

	/// <summary>What is typed in the key field; it is used when "Use key" is pressed (not on every keystroke).</summary>
	public string MapKeyDraft
	{
		get => _mapKeyDraft;
		set
		{
			if (SetProperty(ref _mapKeyDraft, value ?? string.Empty))
			{
				OnPropertyChanged(nameof(MapKeyChanged));
				SaveMapKeyCommand.ChangeCanExecute();
			}
		}
	}

	public bool MapKeyChanged =>
		!string.Equals(_mapKeyDraft.Trim(), _settings.MapApiKey, StringComparison.Ordinal);

	public Command SaveMapKeyCommand { get; }

	public Command<string> SelectMapEngineCommand { get; }

	public bool MapEngineIsCarto => _settings.MapEngine == MapEngine.Carto;

	public bool MapEngineIsLeaflet => _settings.MapEngine == MapEngine.Leaflet;

	private void SelectMapEngine(string? id)
	{
		_settings.MapEngine =
			string.Equals(id, MapAvailability.LeafletId, StringComparison.Ordinal)
				? MapEngine.Leaflet
				: MapEngine.Carto;

		Notify(nameof(MapEngineIsCarto), nameof(MapEngineIsLeaflet));
	}

	public string MapKeyStatus
	{
		get
		{
			SettingsStrings strings = _localization.CurrentStrings.Settings;

			return !MapAvailability.HasKey ? strings.MapKeyStatusMissing : MapAvailability.IsRejected
					? strings.MapKeyStatusInvalid
					: strings.MapKeyStatusSet;
		}
	}

	private void SaveMapKey()
	{
		_settings.MapApiKey = _mapKeyDraft.Trim();

		Notify(nameof(MapKeyChanged), nameof(MapKeyStatus));
		SaveMapKeyCommand.ChangeCanExecute();
	}

	// B7 — offline: the city map download (Settings, Offline) and the boards kept per stop.

	private CancellationTokenSource? _cityTilesCancellation;

	/// <summary>Downloads the city map: the estimate first, progress while it runs, how it went after.</summary>
	public AsyncCommand DownloadCityTilesCommand { get; }

	public Command StopCityTilesCommand { get; }

	/// <summary>Deletes the downloaded city map from the device.</summary>
	public AsyncCommand RemoveCityTilesCommand { get; }

	/// <summary>Shown BEFORE the download: the tile count times an average tile weight.</summary>
	public string CityTilesEstimate => string.Format(CultureInfo.CurrentCulture,
		_localization.CurrentStrings.Settings.OfflineEstimate,
		Math.Round(CityTiles.EstimateBytes() / (1024.0 * 1024.0)));

	public bool CityTilesDownloading
	{
		get;
		private set => SetProperty(ref field, value, [nameof(CityTilesIdle)]);
	}

	public bool CityTilesIdle => !CityTilesDownloading;

	/// <summary>0..1 while the download runs.</summary>
	public double CityTilesProgress { get; private set => SetProperty(ref field, value); }

	public string CityTilesStatus
	{
		get;
		private set => SetProperty(ref field, value, [nameof(HasCityTilesStatus)]);
	} = string.Empty;

	public bool HasCityTilesStatus => CityTilesStatus.Length > 0;

	/// <summary>What the offline section says about the downloaded city map.</summary>
	public string CityTilesSizeText { get; private set => SetProperty(ref field, value); } = string.Empty;

	private async Task DownloadCityTilesAsync()
	{
		CityTilesDownloading = true;
		CityTilesProgress = 0;
		CityTilesStatus = string.Empty;

		var progress =
			new Progress<(int Settled, int Total)>(
				at =>
				{
					// Reports still queued when the download ends must not cover how it went.
					if (!CityTilesDownloading) return;

					CityTilesProgress = (double)at.Settled / at.Total;
					CityTilesStatus = string.Format(CultureInfo.CurrentCulture, _localization.CurrentStrings.Settings.OfflineDownloading, at.Settled, at.Total);
				});

		using var stop = new CancellationTokenSource();

		_cityTilesCancellation = stop;

		try
		{
			CityTilesDownload result = await _cityTiles.DownloadAsync(progress, _settings.CityTilesWifiOnly, stop.Token);

			if (result.Outcome == CityTilesOutcome.Done)
			{
				// The DVB plans belong to the offline set: the same button brings their current editions.
				await _networkMaps.SyncAsync(_settings.CityTilesWifiOnly, force: true, stop.Token);
			}

			SettingsStrings strings = _localization.CurrentStrings.Settings;

			CityTilesDownloading = false;
			CityTilesStatus =
				result.Outcome switch
				{
					CityTilesOutcome.Skipped => strings.OfflineSkippedMetered,
					CityTilesOutcome.Stopped => strings.OfflineStopped,
					CityTilesOutcome.Failed => strings.OfflineFailed,
					_ => result.Missing == 0 ? strings.OfflineDone : Format.Count(strings.OfflineMissing, result.Missing)
				};
		}
		finally
		{
			_cityTilesCancellation = null;
			CityTilesDownloading = false;

			await RefreshCityTilesAsync();
		}
	}

	private async Task RemoveCityTilesAsync()
	{
		CityTilesStatus = string.Empty;

		await _cityTiles.RemoveAsync();
		await RefreshCityTilesAsync();
	}

	/// <summary>Reads the size of the downloaded city map; called when the page shows and after downloads.</summary>
	public async Task RefreshCityTilesAsync()
	{
		long bytes = await _cityTiles.MeasureAsync();

		CityTilesSizeText =
			bytes == 0
				? _localization.CurrentStrings.Settings.OfflineNone
				: string.Format(CultureInfo.CurrentCulture, _localization.CurrentStrings.Settings.OfflineSize,
					Math.Round(bytes / (1024.0 * 1024.0), 1));
	}

	protected override void OnDisposing()
	{
		// A download still running when the page is left stops with it (what arrived stays).
		_cityTilesCancellation?.Cancel();
	}

	private void OnMapAvailabilityChanged(object? sender, EventArgs e) =>
		OnUi(() =>
		{
			Notify(nameof(MapKeyStatus), nameof(MapKeyChanged), nameof(MapEngineIsCarto),
				nameof(MapEngineIsLeaflet));
		});

	/// <summary>The UI languages, one row each (the names are their own, never translated).</summary>
	public ChoiceGroup Languages { get; }
	public AsyncCommand ResetCommand { get; }

	/// <summary>Asks before the settings are reset (title).</summary>
	public Func<string, Task<bool>>? Confirm { get; set; }

	/// <summary>The plain stored switches; the page binds them directly (<c>Settings.ShowPlatforms</c>).</summary>
	public AppSettings Settings => _settings;

	/// <summary>Whether this build has a Windows Widgets Board to feed (the row is hidden without it).</summary>
	public bool ShowWindowsWidgets =>
#if WINDOWS
		true;
#else
		false;
#endif

	public AsyncCommand ShareLogCommand { get; }
	public Command ClearLogCommand { get; }
	public AsyncCommand CopyInterfacesCommand { get; }

	/// <summary>Build and the version of every interface, as the log file starts with it (see <see cref="AppInterfaces"/>).</summary>
	public string InterfaceReport => field ??= AppInterfaces.Report();

	/// <summary>Name of the selected provider, shown on the entry row.</summary>
	public string ProviderText =>
		_providers.Selected is { } provider
			? provider.IsExperimental
				? $"{provider.Name} \u00b7 {provider.FullName} \u00b7 {_localization.CurrentStrings.Provider.Experimental}"
				: $"{provider.Name} \u00b7 {provider.FullName}"
			: string.Empty;

	private void OnProviderChanged(object? sender, string providerId) => OnUi(() => OnPropertyChanged(nameof(ProviderText)));

	// ----- Journeys -----

	public double MaxResults
	{
		get => _settings.MaxResults;
		set
		{
			_settings.MaxResults = (int)Math.Round(value);
			Notify(nameof(MaxResults), nameof(MaxResultsText));
		}
	}

	public string MaxResultsText =>
		$"{_settings.MaxResults} {_localization.CurrentStrings.Settings.ResultsDescription}";

	/// <summary>Lead time for newly followed journeys; existing ones keep their own (changeable per journey).</summary>
	public double LeadMinutes
	{
		get => _settings.DefaultLeadMinutes;
		set
		{
			_settings.DefaultLeadMinutes = (int)Math.Round(value);
			Notify(nameof(LeadMinutes), nameof(LeadText));
		}
	}

	public string LeadText => string.Format(_localization.CurrentStrings.Settings.LeadMinutesDescription,
		_settings.DefaultLeadMinutes);

	// B5 — ride companion: the get-off alarm (0/1/2/3 minutes, off at 0; a sound choice beside it).

	public const int GetOffAlarmFloor = 0;
	public const int GetOffAlarmCeiling = 3;

	/// <summary>Slider value; a whole minute is stored, like the other lead sliders.</summary>
	public double GetOffAlarmMinutes
	{
		get => _settings.GetOffAlarmLeadMinutes;
		set
		{
			_settings.GetOffAlarmLeadMinutes = (int)Math.Round(value);
			Notify(nameof(GetOffAlarmMinutes), nameof(GetOffAlarmText));
		}
	}

	public string GetOffAlarmText =>
		_settings.GetOffAlarmLeadMinutes <= GetOffAlarmFloor
			? _localization.CurrentStrings.Settings.GetOffAlarmOff
			: string.Format(_localization.CurrentStrings.Settings.GetOffAlarmLead,
				_settings.GetOffAlarmLeadMinutes);

	public double TimeoutSeconds
	{
		get => _settings.TimeoutSeconds;
		set
		{
			_settings.TimeoutSeconds = (int)Math.Round(value / 5.0) * 5;
			Notify(nameof(TimeoutSeconds), nameof(TimeoutText));
		}
	}

	public string TimeoutText =>
		string.Format(_localization.CurrentStrings.Settings.RequestTimeoutDescription,
			_settings.TimeoutSeconds);

	public const double MinResults = AppSettings.MinResults;

	public const double MaxResultsLimit = AppSettings.MaxResultsLimit;

	// ----- Developer options -----

	public bool DeveloperOptions
	{
		get => _settings.DeveloperOptions;
		set
		{
			_settings.DeveloperOptions = value;
			OnPropertyChanged();
			Notify(nameof(Settings), nameof(LogToFile), nameof(HasLog));
		}
	}

	public bool LogToFile
	{
		get => _settings.LogToFile;
		set
		{
			_settings.LogToFile = value;
			OnPropertyChanged();
			RefreshLog();
		}
	}

	/// <summary>There is a log (or one is being written) to share or delete.</summary>
	public bool HasLog => DeveloperOptions && (LogToFile || DiagnosticLog.Exists);

	/// <summary>Where the log file is, how big it is, and why writing failed if it did.</summary>
	public string LogInfo { get; private set; } = DescribeLog();

	private static string DescribeLog()
	{
		// Only on the PC can one go to the file; a phone shares it.
		string path = DiagnosticLog.FilePath is not { } full ? "-" : OperatingSystem.IsWindows() ? full : Path.GetFileName(full);

		string size =
			DiagnosticLog.Exists && DiagnosticLog.FilePath is { } file
				? $" ({new FileInfo(file).Length / 1024.0:0.#} KB)"
				: string.Empty;

		return DiagnosticLog.LastError is { } error ? $"{path}{size}\n{error}" : $"{path}{size}";
	}

	/// <summary>Called when the page appears: the file may have grown or appeared since.</summary>
	public void RefreshLog()
	{
		LogInfo = DescribeLog();
		Notify(nameof(HasLog), nameof(LogInfo));
	}

	private async Task ShareLogAsync()
	{
		if (!DiagnosticLog.Exists || DiagnosticLog.FilePath is not { } path)
		{
			RefreshLog();

			return;
		}

		await DDjourneys.Support.Sharing.FileSharing.ShareAsync(path, "text/plain", _localization.CurrentStrings.Settings.LogToFile);
	}

	private void ClearLog()
	{
		DiagnosticLog.Delete();
		RefreshLog();
	}

	// ----- Place search -----

	public double SearchDelayMs
	{
		get => _settings.SearchDelayMs;
		set
		{
			_settings.SearchDelayMs = (int)Math.Round(value / 50.0) * 50;
			Notify(nameof(SearchDelayMs), nameof(SearchDelayText));
		}
	}

	public string SearchDelayText =>
		string.Format(_localization.CurrentStrings.Settings.SearchDelayDescription, _settings.SearchDelayMs);

	public double MinQueryLength
	{
		get => _settings.MinQueryLength;
		set
		{
			_settings.MinQueryLength = (int)Math.Round(value);
			Notify(nameof(MinQueryLength), nameof(MinQueryLengthText));
		}
	}

	public string MinQueryLengthText =>
		string.Format(_localization.CurrentStrings.Settings.MinQueryLengthDescription,
			_settings.MinQueryLength);

	public const double MinQueryLengthFloor = AppSettings.MinQueryLengthFloor;

	public const double MinQueryLengthCeiling = AppSettings.MinQueryLengthCeiling;

	public const double MinSearchDelay = AppSettings.MinSearchDelayMs;

	public const double MaxSearchDelay = AppSettings.MaxSearchDelayMs;

	private async Task CopyInterfacesAsync()
	{
		await Clipboard.Default.SetTextAsync(InterfaceReport);

		await Toast.Make(_localization.CurrentStrings.Extras.ShareStopCopied).Show();
	}

	public string Version
	{
		get
		{
			try
			{
				return string.Format(_localization.CurrentStrings.Settings.VersionPrefix,
					AppInfo.Current.VersionString, AppInfo.Current.BuildString);
			}
			catch (Exception)
			{
				return "DDjourneys";
			}
		}
	}

	// ----- Appearance: details live on their own page -----

	/// <summary>Current choice in one line, for example "System · Default · Open Sans".</summary>
	public string AppearanceSummary => AppearanceViewModel.Summary(_localization);

	private void OnThemeChanged(object? sender, EventArgs e) => OnUi(() => OnPropertyChanged(nameof(AppearanceSummary)));

	private void SelectLanguage(string languageCode)
	{
		try
		{
			_localization.SetLanguage(languageCode);
			_settings.LanguageCode = _localization.LanguageCode;
			RefreshLocalizedProperties();
		}
		catch (Exception ex) { DiagnosticLog.Write($"Language change failed: {ex}"); }
	}

	private void RefreshLocalizedProperties()
	{
		// Most rows of the page word something.
		OnPropertyChanged(string.Empty);
	}

	private async Task ResetAsync()
	{
		if (Confirm is { } confirm && !await confirm(_localization.CurrentStrings.Settings.ResetJourneySettings)) return;

		_settings.ResetJourneyDefaults();
		OnPropertyChanged(string.Empty);
	}
}