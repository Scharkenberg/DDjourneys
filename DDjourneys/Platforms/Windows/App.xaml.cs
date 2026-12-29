using DDjourneys.Platforms.Windows;
using DDjourneys.Platforms.Windows.LiveJourney;
using DDjourneys.Platforms.Windows.Widgets;

namespace DDjourneys.WinUI
{
	public partial class App : MauiWinUIApplication
	{
		public App()
		{
			WindowsTrace.Bootstrap();

			WindowsTrace.Write($"Process start: {string.Join(' ', Environment.GetCommandLineArgs())}");

			UnhandledException += (_, e) => WindowsTrace.Write("Unhandled UI exception", e.Exception);

			// Before anything else: a notification click that started this process needs it registered.
			WindowsNotificationHost.Register();
			WindowsBackground.Initialize(WindowsNotificationHost.Embedded);

			WindowsWidgets.RegisterClassObject();

			this.InitializeComponent();
		}

		protected override MauiApp CreateMauiApp()
		{
			try
			{
				MauiApp app = MauiProgram.CreateMauiApp();

				// Every MAUI window: closing hides it while a journey is monitored (see WindowsBackground).
				Microsoft.Maui.Handlers.WindowHandler.Mapper.AppendToMapping(
					"DDjourneysBackground",
					(handler, _) =>
					{
						if (handler.PlatformView is Microsoft.UI.Xaml.Window window)
						{
							WindowsBackground.Attach(window);
							WindowPlacement.Attach(window);
							WindowsVisibility.Attach(window);
							WindowsMaterial.Attach(window);
							WindowsBackKeys.Attach(window);
						}
					});

				WindowsNotificationHost.Initialize(app.Services);

				WindowsWidgets.Initialize(app.Services.GetRequiredService<Support.Widgets.WidgetLoader>());
				WindowsJumpList.Attach();

				return app;
			}
			catch (Exception ex)
			{
				WindowsTrace.Write("CreateMauiApp failed", ex);

				throw;
			}
		}
	}
}
