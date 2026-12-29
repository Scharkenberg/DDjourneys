using CommunityToolkit.Maui;
using DDjourneys.Contract;
using DDjourneys.Core.Api;
using DDjourneys.Core.Diagnostics;
using DDjourneys.Core.Providers;
using DDjourneys.Core.Providers.Abstractions;
using DDjourneys.Core.Providers.OpenData;
using DDjourneys.Core.Providers.Parking;
using DDjourneys.Core.Providers.Shared;
using DDjourneys.Core.Providers.Tlms;
using DDjourneys.Core.Providers.Trias;
using DDjourneys.Core.Providers.Vvo;
using DDjourneys.Core.Services;
using DDjourneys.Core.Tracking;
using DDjourneys.Core.Tracking.Live;
using DDjourneys.Localization;
using DDjourneys.Pages;
using DDjourneys.Support;
using Microsoft.Maui.LifecycleEvents;

namespace DDjourneys;

public static class MauiProgram
{
	public static MauiApp CreateMauiApp()
	{
		Perf.Start("app");

		var builder = MauiApp.CreateBuilder();

		builder.UseMauiApp<App>()
			// A sheet has a rim of its own (16): the popup's 45 a side on top of it left 198 of a window 320 wide.
			.UseMauiCommunityToolkit(options => options.SetPopupDefaults(new DefaultPopupSettings { Margin = 0, Padding = 0 }))
			// Icon is a Shape of its own: MAUI registers handlers per shape type (Path, Rectangle ...), not for Shape.
			.ConfigureMauiHandlers(handlers =>
			{
				// Boxes and rails as plain native views, not drawn shapes (see PlainBoxHandler); on Windows and iOS icons too (IconHandler).
				handlers.AddHandler<BoxView, DDjourneys.Controls.PlainBoxHandler>();
				handlers.AddHandler<DDjourneys.Controls.Rail, DDjourneys.Controls.PlainBoxHandler>();
#if WINDOWS
				handlers.AddHandler<DDjourneys.Controls.Icon, DDjourneys.Controls.IconHandler>();
#elif IOS
				handlers.AddHandler<DDjourneys.Controls.Icon, Platforms.iOS.IconHandler>();
#else
				handlers.AddHandler<DDjourneys.Controls.Icon, Microsoft.Maui.Handlers.ShapeViewHandler>();
#endif
#if WINDOWS
				handlers.AddHandler<ShellSection, Platforms.Windows.QuietShellSectionHandler>();
				handlers.AddHandler<ShellItem, WinUI.TabBarHandler>();
#endif
#if ANDROID
				handlers.AddHandler<Platforms.Android.NativeMapView, Platforms.Android.NativeMapHandler>();
				handlers.AddHandler<Shell, Platforms.Android.PaletteShellHandler>();
				handlers.AddHandler<ShellItem, Platforms.Android.QuietShellItemHandler>();
#endif
#if IOS
				handlers.AddHandler<Shell, Platforms.iOS.QuietShellRenderer>();
#endif
			}).ConfigureFonts(fonts =>
			{
				fonts.AddFont("OpenSans-Regular.ttf", "OpenSansRegular");
				fonts.AddFont("OpenSans-Semibold.ttf", "OpenSansSemibold");
				// Inter Tight as two static instances (MAUI cannot select weights from a variable font).
				fonts.AddFont("InterTight-Regular.ttf", "InterTightRegular");
				fonts.AddFont("InterTight-SemiBold.ttf", "InterTightSemiBold");
			});

#if WINDOWS && DEBUG
		InstallLabelContainerDiagnostics();
#endif

		Support.Digits.Install();

#if ANDROID
		Platforms.Android.NativeStyling.Install();
#endif

#if WINDOWS
		Platforms.Windows.NativeStyling.Install();
#endif

#if IOS
		Platforms.iOS.NativeStyling.Install();
#endif

		// Versioned on-device storage: bring it up to date before anything reads it.
		AppStorage.Upgrade();

		var settings = new AppSettings();
		ApiClient.DefaultTimeout = TimeSpan.FromSeconds(settings.TimeoutSeconds);

		try
		{
			DiagnosticLog.FilePath = System.IO.Path.Combine(FileSystem.AppDataDirectory, "diagnostics.log");
		}
		catch (Exception)
		{
			DiagnosticLog.FilePath = null;
		}

		DiagnosticLog.StartInfo = AppInterfaces.Report;
#if ANDROID
		Platforms.Android.WebViewDiagnostics.Install();
#endif

		// Opt-in only: without the developer option nothing is logged and a leftover file is removed.
		DiagnosticLog.Enabled = settings.LogToFile;

		if (DiagnosticLog.Enabled)
		{
			DiagnosticLog.Write(
				$"[App] {AppInfo.Current.Name} {AppInfo.Current.VersionString} on {DeviceInfo.Current.Platform} {DeviceInfo.Current.VersionString}, provider '{settings.ProviderId}'");
		}

		if (!DiagnosticLog.Enabled)
		{
			DiagnosticLog.Delete();
		}

		LocalizationInitializer.Initialize(settings);

		builder.Services.AddSingleton(settings);

		// In place of MAUI's own: the Animations switch stops every MAUI animation at its clock.
		builder.Services.AddScoped<Microsoft.Maui.Animations.ITicker, MotionTicker>();

		// Core services.
		builder.Services.AddSingleton<ApiClient>();
		builder.Services.AddSingleton<VvoApiClient>();

		// Providers: every provider registers its description; the registry holds the user's choice.
		builder.Services.AddSingleton(VvoProviderInfo.Value);
		builder.Services.AddSingleton(TriasProviderInfo.Value);
		builder.Services.AddSingleton(
			services => new TriasClient(services.GetRequiredService<ApiClient>(),
				new PreferencesKeyValueStore()));
		builder.Services.AddSingleton<TriasProvider>();
		builder.Services.AddSingleton<IJourneyProvider>(
			services => services.GetRequiredService<TriasProvider>());
		builder.Services.AddSingleton<IDepartureProvider>(
			services => services.GetRequiredService<TriasProvider>());
		builder.Services.AddSingleton<ILocationProvider>(
			services => services.GetRequiredService<TriasProvider>());
		builder.Services.AddSingleton(
			services => new ProviderRegistry(services.GetServices<ProviderInfo>(), () => settings.ProviderId,
				id => settings.ProviderId = id));

		builder.Services.AddSingleton<VvoJourneyProvider>();
		builder.Services.AddSingleton<IJourneyProvider>(
			services => services.GetRequiredService<VvoJourneyProvider>());

		builder.Services.AddSingleton(services => new VvoNetworkProvider(services.GetRequiredService<VvoApiClient>())
			{
				ZoneFile = Path.Combine(FileSystem.CacheDirectory, "tariff-zones.json")
			});
		builder.Services.AddSingleton<IDepartureProvider>(
			services => services.GetRequiredService<VvoNetworkProvider>());
		builder.Services.AddSingleton<INetworkInfoProvider>(
			services => services.GetRequiredService<VvoNetworkProvider>());
		builder.Services.AddSingleton<ILiveVehicleProvider, TlmsVehicleProvider>();
		builder.Services.AddSingleton<VehicleStreamHub>();
		builder.Services.AddSingleton<IOpenDataProvider, DresdenOpenDataProvider>();
		builder.Services.AddSingleton<OpenDataService>();
		builder.Services.AddSingleton<IParkingProvider, VvoParkingProvider>();
		builder.Services.AddSingleton<ParkingService>();
		builder.Services.AddSingleton<GbfsClient>();
		builder.Services.AddSingleton<SharedMobilityService>();
		builder.Services.AddSingleton<IStopAreaProvider>(
			services => services.GetRequiredService<TriasProvider>());
		builder.Services.AddSingleton<IStopAreaProvider>(
			services => services.GetRequiredService<VvoNetworkProvider>());
		builder.Services.AddSingleton<StopAreaService>();
		builder.Services.AddSingleton<Support.PlannerLauncher>();
		builder.Services.AddSingleton<DepartureService>();
		builder.Services.AddSingleton<LineCourseService>();

		// The lines seen at the stops the app loaded (line search); fed by the two services as a side effect.
		builder.Services.AddSingleton<LineIndex>();
		builder.Services.AddSingleton<LegRunResolver>();

		// Where vehicles are by their times; each page keeps its own.
		builder.Services.AddTransient<LineEstimates>();
		builder.Services.AddTransient<AreaEstimates>();
		builder.Services.AddSingleton<JourneyRefresher>();
		builder.Services.AddSingleton<WalkDirections>();
		builder.Services.AddSingleton<StopPlatforms>();
		builder.Services.AddSingleton<Support.Widgets.WidgetLoader>();
#if WINDOWS
		builder.Services.AddSingleton<Support.Widgets.IWidgetStore>(
			services => new Support.Widgets.KeyValueWidgetStore(new PreferencesKeyValueStore()));
		builder.Services.AddTransient<Pages.WidgetSetupPage>();
#elif ANDROID
		builder.Services.AddSingleton<Support.Widgets.IWidgetStore, Platforms.Android.Widgets.AndroidWidgetStore>();
#endif
		builder.Services.AddSingleton<NetworkService>();

		builder.Services.AddSingleton<BrouterClient>();
		builder.Services.AddSingleton<JourneyService>(
			services => new JourneyService(services.GetRequiredService<IEnumerable<IJourneyProvider>>(),
				services.GetRequiredService<ProviderRegistry>(),
				services.GetRequiredService<StopAreaService>(),
				services.GetRequiredService<BrouterClient>()));
		builder.Services.AddSingleton<FareBorrower>();

		builder.Services.AddSingleton<ILocationProvider, VvoLocationProvider>();
		builder.Services.AddSingleton<LocationService>();
		builder.Services.AddSingleton<DeviceLocator>();

		// Journey tracking is platform-agnostic; a platform only contributes how live state is shown,
		// how polling is kept alive and how notification permission works. Platforms without their
		// own implementations track in-app (the overview page shows everything).
#if ANDROID
		builder.Services.AddSingleton<ILiveJourneySurface, Platforms.Android.LiveJourney.AndroidLiveJourneySurface>();
		builder.Services.AddSingleton<ITrackingRuntime, Platforms.Android.LiveJourney.AndroidTrackingRuntime>();
		builder.Services.AddSingleton<INotificationAccess, Platforms.Android.LiveJourney.AndroidNotificationAccess>();
#elif WINDOWS
		builder.Services.AddSingleton<ILiveJourneySurface, Platforms.Windows.LiveJourney.WindowsLiveJourneySurface>();
		builder.Services.AddSingleton<ITrackingRuntime, InProcessTrackingRuntime>();
		builder.Services.AddSingleton<INotificationAccess, Platforms.Windows.LiveJourney.WindowsNotificationAccess>();
#elif IOS
		builder.Services.AddSingleton<ILiveJourneySurface, Platforms.iOS.LiveJourney.IosLiveJourneySurface>();
		builder.Services.AddSingleton<ITrackingRuntime, Platforms.iOS.LiveJourney.IosTrackingRuntime>();
		builder.Services.AddSingleton<INotificationAccess, Platforms.iOS.LiveJourney.IosNotificationAccess>();
#else
		builder.Services.AddSingleton<ILiveJourneySurface, NoLiveJourneySurface>();
		builder.Services.AddSingleton<ITrackingRuntime, InProcessTrackingRuntime>();
		builder.Services.AddSingleton<INotificationAccess, UnrestrictedNotificationAccess>();
#endif
		builder.Services.AddSingleton<TrackingCallbackBridge>();
		builder.Services.AddSingleton<Tracking.TrackedJourneyNavigator>();

		// Schutzengel is the DVB/VVO service, so it always requeries through the VVO provider.
		// (Platforms.Windows.NoOpJourneyTracker remains available to switch tracking off.)
		builder.Services.AddSingleton<IJourneyTracker>(
			services => new Tracking.Schutzengel.SchutzengelJourneyTracker(
				services.GetRequiredService<VvoJourneyProvider>(),
				services.GetRequiredService<TrackingCallbackBridge>(),
				services.GetRequiredService<ILiveJourneySurface>(),
				services.GetRequiredService<ITrackingRuntime>(),
				services.GetRequiredService<INotificationAccess>(),
				defaultLeadMinutes: () => services.GetRequiredService<AppSettings>().DefaultLeadMinutes,
				locations: services.GetRequiredService<LocationService>(),
				planner: services.GetRequiredService<Support.PlannerLauncher>(),
				navigator: services.GetRequiredService<Tracking.TrackedJourneyNavigator>(),
				network: services.GetRequiredService<NetworkService>(),
				providers: services.GetRequiredService<ProviderRegistry>(),
				getOffLeadMinutes: () => services.GetRequiredService<AppSettings>().GetOffAlarmLeadMinutes,
				getOffAlarmSound: () => services.GetRequiredService<AppSettings>().GetOffAlarmSound));

		builder.Services.AddSingleton(
			services => new Lazy<IJourneyTracker>(() => services.GetRequiredService<IJourneyTracker>()));

		// External contract (links, intents, protocol launches): see docs/EXTERNAL_CONTRACT.md.
		builder.Services.AddSingleton<ICallbackLauncher, PlatformCallbackLauncher>();
		builder.Services.AddSingleton<ContractResponder>();
		builder.Services.AddSingleton<ContractSession>();
		builder.Services.AddSingleton<ContractPlaceResolver>();
		builder.Services.AddSingleton<ContractInbox>();

#if WINDOWS
		builder.ConfigureLifecycleEvents(
			events => events.AddWindows(
				windows => windows
					// WinUI's own opaque page/navigation backgrounds must not hide the window material. At launch, not in
					// the App constructor: Application.Resources failed there with E_UNEXPECTED (seen in the debugger).
					.OnLaunching((_, _) => Platforms.Windows.WindowsMaterial.Prepare())
					.OnAppInstanceActivated(Platforms.Windows.WindowsContractActivation.Handle)));
#elif IOS
		builder.ConfigureLifecycleEvents(Platforms.iOS.IosLifecycle.Configure);
#endif

		builder.Services.AddSingleton(
			services => new PlaceStore(new PreferencesKeyValueStore(),
				services.GetRequiredService<ProviderRegistry>()));

		// Pages are transient; view models are added with their pages.
		builder.Services.AddTransient<PlanPage>();
		builder.Services.AddTransient<PlanViewModel>();

		builder.Services.AddTransient<PlaceSearchPage>();
		builder.Services.AddTransient<PlaceSearchViewModel>();

		builder.Services.AddTransient<ResultsPage>();
		builder.Services.AddTransient<ResultsViewModel>();

		builder.Services.AddTransient<JourneyPage>();
		builder.Services.AddTransient<JourneyViewModel>();

		builder.Services.AddTransient<StartSettingsPage>();
		builder.Services.AddTransient<StartSettingsViewModel>();

		builder.Services.AddTransient<SettingsPage>();
		builder.Services.AddTransient<SettingsViewModel>();
		builder.Services.AddTransient<AppearancePage>();
		builder.Services.AddTransient<AppearanceViewModel>();

		builder.Services.AddTransient<TrackedJourneysPage>();
		builder.Services.AddTransient<TrackedJourneysViewModel>();

		builder.Services.AddTransient<ExpertPage>();
		builder.Services.AddTransient<ExpertViewModel>();

		builder.Services.AddTransient<ProvidersPage>();
		builder.Services.AddTransient<AboutPage>();
		builder.Services.AddTransient<ProvidersViewModel>();

		builder.Services.AddTransient<DeparturesPage>();
		builder.Services.AddTransient<DeparturesViewModel>();
		builder.Services.AddTransient<VehiclesPage>();
		builder.Services.AddTransient<MapPage>();
		builder.Services.AddSingleton<Support.NetworkMapStore>();
		builder.Services.AddSingleton<Support.CityTilesStore>();
		builder.Services.AddSingleton<Support.ZonePlanStore>();
		builder.Services.AddTransient<ZonePlanPage>();
		builder.Services.AddTransient<VehiclesViewModel>();
		builder.Services.AddTransient<RunPage>();
		builder.Services.AddTransient<RunViewModel>();
		builder.Services.AddTransient<DisruptionsPage>();
		builder.Services.AddTransient<DisruptionPage>();
		builder.Services.AddTransient<DisruptionsViewModel>();

		builder.Services.AddTransient<RoutingSettingsPage>();
		builder.Services.AddTransient<RoutingSettingsViewModel>();

#if ANDROID
		// After the handler set its own client, which lets a page that ran out of memory take the app with it.
		Microsoft.Maui.Handlers.HybridWebViewHandler.Mapper.AppendToMapping("Rescue",
			(handler, _) =>
			{
				if (handler is Microsoft.Maui.Handlers.HybridWebViewHandler own) own.PlatformView.SetWebViewClient(new Platforms.Android.RescueWebViewClient(own));
			});
#endif

		var provider = builder.Build();

		// The sun mode follows the selected provider's central city; switching providers re-evaluates it.
		ProviderRegistry providers = provider.Services.GetRequiredService<ProviderRegistry>();
		Theme.SunCenter = () => providers.Selected?.Center;
		providers.SelectionChanged += (_, _) => Theme.Refresh();

		Perf.Start("services");

		return provider;
	}

#if WINDOWS && DEBUG
	private static void InstallLabelContainerDiagnostics()
	{
		foreach (string key in new[]
		{
			nameof(IView.Background),
			nameof(IView.Clip),
			nameof(IView.Shadow)
		})
		{
			Microsoft.Maui.Handlers.LabelHandler.Mapper.PrependToMapping(
				key,
				(handler, view) =>
				{
					if (handler.PlatformView is Microsoft.UI.Xaml.FrameworkElement
						{
							Parent: { } parent
						}
						&& parent is not Microsoft.UI.Xaml.Controls.Panel)
					{
						DiagnosticLog.Write(
							$"[DIAG] Label '{(view as Label)?.Text}': " +
							$"{key} mapped while its TextBlock is parented by " + $"{parent.GetType().Name}");
					}
				});
		}
	}
#endif
}
