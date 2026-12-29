using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Text;
using DDjourneys.Core.Contract;
using DDjourneys.Core.Diagnostics;
using DDjourneys.Core.Widgets;
using DDjourneys.Platforms.Windows.LiveJourney;
using DDjourneys.Support.Widgets;
using Microsoft.Windows.Widgets.Providers;
using WinRT;

namespace DDjourneys.Platforms.Windows.Widgets;

/// <summary>
/// The app's side of the Windows Widgets Board. The board CoCreates a class, so the app registers a class factory for it at
/// startup, which hands out the <see cref="DdWidgetProvider"/>. An app cannot pin a widget itself: the user does that in the
/// board's picker, and the widget's set-up action opens the set-up page.
/// </summary>
internal static partial class WindowsWidgets
{
	/// <summary>The class the board CoCreates; the same value as the manifest's com:Class and CreateInstance ClassId.</summary>
	internal const string ProviderClassId = "8F1D5A53-2A1F-4B0B-B5E1-1D2A6C90F3D7";

	/// <summary>The manifest's id of the route widget (the other definition is the departures widget).</summary>
	internal const string RouteDefinition = "Route_Widget";

	/// <summary>Fetches the rows; null until the app is built.</summary>
	internal static WidgetLoader? Loader { get; private set; }

	private static string _registration = "not tried yet";

	private static readonly ConcurrentDictionary<string, WidgetCardSize> Sizes = new(StringComparer.Ordinal);

	/// <summary>The size the board shows the widget in (medium until it says otherwise).</summary>
	internal static WidgetCardSize SizeOf(string id) =>
		Sizes.TryGetValue(id, out WidgetCardSize size) ? size : WidgetCardSize.Medium;

	/// <summary>Notes the size from a context the board sent.</summary>
	internal static void RememberSize(WidgetContext context) =>
		Sizes[context.Id] =
			context.Size switch
			{
				Microsoft.Windows.Widgets.WidgetSize.Small => WidgetCardSize.Small,
				Microsoft.Windows.Widgets.WidgetSize.Large => WidgetCardSize.Large,
				_ => WidgetCardSize.Medium
			};

	/// <summary>Called when the app is built: from now on there are words and rows for the cards.</summary>
	internal static void Initialize(WidgetLoader loader)
	{
		Loader = loader;

		try
		{
			WidgetUpdaterWin.Start();
		}
		catch (Exception ex)
		{
			WindowsTrace.Write("[Widgets] serving the pinned widgets failed", ex);
		}
	}

	/// <summary>
	/// Registers the widget provider class object. In the App constructor: the board waits for it after it started the app,
	/// and building MAUI takes seconds.
	/// </summary>
	internal static void RegisterClassObject()
	{
		try
		{
			int hr = CoRegisterClassObject(
				Guid.Parse(ProviderClassId),
				new WidgetProviderFactory(),
				0x4, // CLSCTX_LOCAL_SERVER
				0x1, // REGCLS_MULTIPLEUSE (REGCLS_SINGLEUSE is 0): the one running app serves every request of the board
				out uint cookie);

			Marshal.ThrowExceptionForHR(hr);

			_registration = $"registered (cookie {cookie}) at {DateTimeOffset.Now:HH:mm:ss.fff}";

			WindowsTrace.Write($"[Widgets] class object registered ({ProviderClassId})");
		}
		catch (Exception ex)
		{
			_registration = $"FAILED: {ex.Message}";

			WindowsTrace.Write("[Widgets] registering the widget provider failed", ex);
		}
	}

	/// <summary>
	/// What decides whether the board can add a widget of this app, as text to copy: "Error adding your widget" gives no
	/// reason of its own.
	/// </summary>
	internal static async Task<string> DiagnosticsAsync()
	{
		StringBuilder report = new();

		report.AppendLine($"Process {Environment.ProcessId}: {string.Join(' ', Environment.GetCommandLineArgs())}");

		report.AppendLine($"Class object {ProviderClassId}: {_registration}");
		report.AppendLine(SelfTest());
		report.AppendLine($"Early log: {(DiagnosticLog.Enabled ? "on" : "off")}, start error: {WindowsTrace.BootstrapError ?? "none"}");
		report.AppendLine($"Loader: {(Loader is null ? "not ready" : "ready")}");

		try
		{
			global::Windows.ApplicationModel.Package package = global::Windows.ApplicationModel.Package.Current;

			report.AppendLine($"Package: {package.Id.FullName}");
			report.AppendLine($"Installed at: {package.InstalledLocation.Path}");

			foreach (string name in new[] { "provider", "departures", "departures_dark", "route", "route_dark" })
			{
				string file = Path.Combine(package.InstalledLocation.Path, "Assets", "Widgets", name + ".png");

				report.AppendLine($"  {name}.png: {(File.Exists(file) ? $"{new FileInfo(file).Length} bytes" : "MISSING")}");
			}

			global::Windows.ApplicationModel.AppExtensions.AppExtensionCatalog catalog =
				global::Windows.ApplicationModel.AppExtensions.AppExtensionCatalog.Open("com.microsoft.windows.widgets");

			IReadOnlyList<global::Windows.ApplicationModel.AppExtensions.AppExtension> found = await catalog.FindAllAsync();

			int own = 0;

			foreach (global::Windows.ApplicationModel.AppExtensions.AppExtension extension in found)
			{
				if (extension.Package.Id.FamilyName == package.Id.FamilyName)
				{
					own++;

					global::Windows.Storage.StorageFolder folder = await extension.GetPublicFolderAsync();

					report.AppendLine($"Windows knows the widget extension '{extension.Id}' of this package (public folder: {folder.Path})");
				}
			}

			report.AppendLine(own == 0
				? "Windows knows NO widget extension of this package: the registration in the manifest did not take (reinstall the package)."
				: $"{own} widget extension(s) registered.");
		}
		catch (Exception ex)
		{
			report.AppendLine($"Package information failed: {ex.Message}");
		}

		try
		{
			string[] pinned = PinnedIds();

			report.AppendLine($"Widgets on the board: {pinned.Length}");

			foreach (string id in pinned)
			{
				WidgetConfig? config = WidgetStore.LoadConfig(id);

				report.AppendLine($"  {id}: {(config is null ? "no settings" : $"{config.Kind}, complete: {config.IsComplete}")}");
			}
		}
		catch (Exception ex)
		{
			report.AppendLine($"Widget list failed: {ex.Message}");
		}

		return report.ToString();
	}

	/// <summary>Opens the app as the widget's "open" action asks: the board of the configured stop, or the plan of the saved route.</summary>
	internal static void OpenApp(string id)
	{
		if (WidgetStore.LoadConfig(id) is not { IsComplete: true } config)
		{
			_ = OpenSetupAsync(id);

			return;
		}

		Uri link =
			config.Kind is WidgetKind.Departures or WidgetKind.Arrivals
				? ContractLinks.Departures(Place(config.Stop), config.Kind == WidgetKind.Arrivals)
				: ContractLinks.Plan(Place(config.From), Place(config.To), search: true);

		_ = OpenAsync(link, id);
	}

	/// <summary>Opens the set-up page for one widget (its "set up" action); waits for the shell on a cold start.</summary>
	internal static async Task OpenSetupAsync(string id)
	{
		for (int tries = 0; tries < 40; tries++)
		{
			try
			{
				bool delivered =
					await MainThread.InvokeOnMainThreadAsync(
						() =>
						{
							if (App.Current is not { } app || app.Windows.Count == 0 || Shell.Current?.CurrentPage is null) return false;

							_ = Support.Panes.GoToAsync(Support.Routes.WidgetSetup,
								new ShellNavigationQueryParameters { [Support.Routes.WidgetId] = id });

							_ = WindowsBackground.RevealAsync();

							return true;
						}).ConfigureAwait(false);

				if (delivered) return;
			}
			catch (Exception ex)
			{
				WindowsTrace.Write("Opening the widget set-up failed", ex);
			}

			await Task.Delay(250).ConfigureAwait(false);
		}
	}

	private static async Task OpenAsync(Uri link, string id)
	{
		try
		{
			// This same app handles the protocol (WindowsContractActivation).
			await Launcher.Default.OpenAsync(link).ConfigureAwait(false);
		}
		catch (Exception ex)
		{
			WindowsTrace.Write($"Opening the app for widget {id} failed", ex);

			_ = OpenSetupAsync(id);
		}
	}

	/// <summary>A configured end as the contract names it: "here" is the contract's own default (the device), so it needs no key.</summary>
	private static ContractPlace? Place(WidgetPlace? place) =>
		place is { IsHere: true } ? null : Place(place?.Place);

	/// <summary>A stored place as the contract names it: the stop key when there is one, else the coordinates.</summary>
	private static ContractPlace? Place(DDjourneys.Core.Models.Location? place) =>
		place is null ? null : new ContractPlace(place.Name, place.StopKey, place.Latitude, place.Longitude);

	internal static string[] PinnedIds()
	{
		try
		{
			List<string> ids = [];

			// GetWidgetInfos answers null, not an empty array, while no widget is pinned.
			foreach (WidgetInfo info in WidgetManager.GetDefault().GetWidgetInfos() ?? [])
			{
				if (info.WidgetContext?.Id is { Length: > 0 } id)
				{
					// The sizes of the widgets on the board are known from the first look at it, also after a restart of the app.
					RememberSize(info.WidgetContext);
					ids.Add(id);
				}
			}

			return [.. ids];
		}
		catch
		{
			return [];
		}
	}

	// DllImport, as CoRegisterClassObject below: the LibraryImport generator does not run in the MAUI Windows head (CS8795).
#pragma warning disable SYSLIB1054 // LibraryImport needs its generator, which does not run in this head
	[DllImport("ole32.dll")]
	private static extern int CoCreateInstance(ref Guid clsid, nint outer, uint context, ref Guid iid,
		out nint instance);
#pragma warning restore SYSLIB1054

	/// <summary>Asks COM for the provider class the way the Widgets Board does (local server): the answer tells whether COM can reach it.</summary>
	private static string SelfTest()
	{
		Guid clsid = new(ProviderClassId);
		Guid iid = new("00000000-0000-0000-C000-000000000046");

		try
		{
			int hr = CoCreateInstance(ref clsid, 0, 0x4 /* CLSCTX_LOCAL_SERVER */, ref iid, out nint instance);

			if (instance != 0)
			{
				Marshal.Release(instance);
			}

			return $"COM self-test (CoCreateInstance, local server): 0x{hr:X8} {(hr == 0 ? "ok" : "FAILED")}";
		}
		catch (Exception ex)
		{
			return $"COM self-test threw: {ex.Message}";
		}
	}

	[DllImport("ole32.dll")]
	private static extern int CoRegisterClassObject([MarshalAs(UnmanagedType.LPStruct)] Guid rclsid,
		[MarshalAs(UnmanagedType.IUnknown)] object pUnk, uint dwClsContext, uint flags,
		out uint lpdwRegister);

	[ComVisible(true)]
	private sealed class WidgetProviderFactory : IClassFactory
	{
		private static readonly DdWidgetProvider Provider = new();

		public int CreateInstance(IntPtr pUnkOuter, ref Guid riid, out IntPtr ppvObject)
		{
			ppvObject = IntPtr.Zero;

			WindowsTrace.Write($"[Widgets] the board asks for the provider (interface {riid})");

			if (pUnkOuter != IntPtr.Zero)
			{
				return unchecked((int)0x80040110); // CLASS_E_NOAGGREGATION
			}

			if (riid == typeof(IWidgetProvider).GUID || riid == IUnknown)
			{
				return CreateDdWidgetProvider(out ppvObject);
			}

			return unchecked((int)0x80004002); // E_NOINTERFACE
		}

		int IClassFactory.LockServer(bool fLock) => 0;

		private static Guid IUnknown => Guid.Parse("00000000-0000-0000-C000-000000000046");

		private static int CreateDdWidgetProvider(out IntPtr ppvObject)
		{
			ppvObject = IntPtr.Zero;

			try
			{
				ppvObject = MarshalInspectable<IWidgetProvider>.FromManaged(Provider);

				WindowsTrace.Write("[Widgets] provider handed out");

				return 0;
			}
			catch (Exception ex)
			{
				WindowsTrace.Write("[Widgets] handing out the provider FAILED", ex);

				return unchecked((int)0x80004002);
			}
		}
	}

	// GeneratedComInterface is not for interfaces that cross the WinRT ABI (MarshalInspectable above).
#pragma warning disable SYSLIB1096 // Use 'GeneratedComInterfaceAttribute' instead of 'ComImportAttribute'
	[ComImport, ComVisible(false), InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("00000001-0000-0000-C000-000000000046")]
	private interface IClassFactory
	{
		[PreserveSig]
		int CreateInstance(IntPtr pUnkOuter, ref Guid riid, out IntPtr ppvObject);

		[PreserveSig]
		int LockServer(bool fLock);
	}
#pragma warning restore SYSLIB1096
}
