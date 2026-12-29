using DDjourneys.Contract;
using DDjourneys.Platforms.Windows.LiveJourney;
using DDjourneys.Support;
using Microsoft.Windows.AppLifecycle;
using Microsoft.Windows.AppNotifications;
using ProtocolActivatedEventArgs = global::Windows.ApplicationModel.Activation.IProtocolActivatedEventArgs;

namespace DDjourneys.Platforms.Windows;

/// <summary>
/// Protocol activation (<c>ddjourneys://</c>, registered in Package.appxmanifest) and app notification
/// activation. The app is single-instance: a second launch hands its activation to the running instance
/// and exits, so a link from another app lands in the window the user already has. (.NET 11: the
/// OnAppInstanceActivated lifecycle hook receives the initial and every redirected activation.)
/// </summary>
internal static class WindowsContractActivation
{
	private const string InstanceKey = "dev.Scharkenberg.DDjourneys.main";

	private static int _activations;

	/// <returns>True when the activation was fully handled here (a redirected instance must not open a window).</returns>
	public static bool Handle(Microsoft.UI.Xaml.Application application, AppActivationArguments args)
	{
		try
		{
			WindowsTrace.Write($"Activation kind: {args.Kind}, data: {args.Data?.GetType().Name ?? "none"}");

			AppInstance keyInstance = AppInstance.FindOrRegisterForKey(InstanceKey);

			// An older instance whose UI thread no longer answers would swallow this start (and every later one):
			// it and every other old process are ended, and this start becomes the app.
			if (!keyInstance.IsCurrent && !Answers())
			{
				WindowsTrace.Write("The running instance does not answer; ending the old processes and taking over");
				EndOthers();

				keyInstance = AppInstance.FindOrRegisterForKey(InstanceKey);
			}

			if (!keyInstance.IsCurrent)
			{
				WindowsTrace.Write("Not the current instance; redirecting");

				_ = RedirectAndExitAsync(application, keyInstance, args);

				return true;
			}

			bool firstActivation = Interlocked.Exchange(ref _activations, 1) == 0;

			if (firstActivation)
			{
				AnswerPings();
			}

			if (args.Kind == ExtendedActivationKind.Launch)
			{
				// A cold start from a notification can arrive as a plain launch (the log showed it);
				// the notification payload is only in the process's own activation arguments.
				if (args.Data is global::Windows.ApplicationModel.Activation.ILaunchActivatedEventArgs launch)
				{
					WindowsTrace.Write($"Launch arguments: '{launch.Arguments}'");

					// A jump list entry ("take me home", "departures from here") is a launch with its own arguments.
					AppShortcuts.Submit(AppShortcuts.ParseArguments(launch.Arguments));
				}

				AppActivationArguments own = AppInstance.GetCurrent().GetActivatedEventArgs();

				WindowsTrace.Write($"Own activation kind: {own.Kind}, data: {own.Data?.GetType().Name ?? "none"}");

				// The process's own arguments belong to its first activation only; a redirected launch must not
				// replay the notification that started the process.
				if (firstActivation
					&& own.Kind == ExtendedActivationKind.AppNotification
					&& own.Data is AppNotificationActivatedEventArgs fromLaunch)
				{
					WindowsNotificationHost.Handle(fromLaunch);

					return false;
				}
			}

			if (args.Kind == ExtendedActivationKind.AppNotification
				&& args.Data is AppNotificationActivatedEventArgs notification)
			{
				WindowsNotificationHost.Handle(notification);

				return false;
			}

			if (args.Kind == ExtendedActivationKind.Protocol
				&& args.Data is ProtocolActivatedEventArgs protocol)
			{
				ContractEntry.SubmitUri(protocol.Uri?.AbsoluteUri);
			}

			// A link or a second start of the app: the user wants to see the window (it may be hidden
			// because the app keeps monitoring in the background).
			// Only the process's OWN first activation of a headless (-Embedding) start stays hidden; a later,
			// redirected launch (the user opens the app from Start) must show the window.
			if (!(firstActivation && WindowsNotificationHost.Embedded && args.Kind == ExtendedActivationKind.Launch))
			{
				_ = WindowsBackground.RevealAsync();
			}
		}
		catch (Exception ex)
		{
			WindowsTrace.Write("Activation handling failed", ex);
		}

		return false;
	}

	private const string PingName = @"Local\dev.Scharkenberg.DDjourneys.ping";
	private const string PongName = @"Local\dev.Scharkenberg.DDjourneys.pong";
	private static readonly TimeSpan AnswerLimit = TimeSpan.FromSeconds(5);

	/// <summary>
	/// The instance that owns the key answers a ping THROUGH its UI thread: a later start can tell a living app
	/// from a hung one (which keeps its key and would take every redirected start with it).
	/// </summary>
	private static void AnswerPings()
	{
		try
		{
			Microsoft.UI.Dispatching.DispatcherQueue? ui = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
			var ping = new EventWaitHandle(false, EventResetMode.AutoReset, PingName);
			var pong = new EventWaitHandle(false, EventResetMode.AutoReset, PongName);

			var listener = new Thread(() =>
			{
				while (true)
				{
					ping.WaitOne();

					// Without a UI queue (this activation did not arrive on the UI thread) the answer says only
					// that the process lives.
					if (ui is null || !ui.TryEnqueue(() => pong.Set()))
					{
						pong.Set();
					}
				}
			})
			{
				IsBackground = true,
				Name = "DDjourneys instance ping"
			};

			listener.Start();
		}
		catch (Exception ex)
		{
			WindowsTrace.Write("Answering instance pings failed", ex);
		}
	}

	/// <summary>False when the instance that owns the key does not answer within <see cref="AnswerLimit"/> (or cannot be asked).</summary>
	private static bool Answers()
	{
		try
		{
			EventWaitHandle? ping, pong;
			long asked = Environment.TickCount64;

			// An instance that is only just starting has the key before it can answer.
			while (!EventWaitHandle.TryOpenExisting(PingName, out ping) | !EventWaitHandle.TryOpenExisting(PongName, out pong))
			{
				ping?.Dispose();
				pong?.Dispose();

				if (Environment.TickCount64 - asked > AnswerLimit.TotalMilliseconds) return false;

				Thread.Sleep(100);
			}

			using (ping!)
			using (pong!)
			{
				pong!.Reset();
				ping!.Set();

				return pong.WaitOne(AnswerLimit);
			}
		}
		catch (Exception ex)
		{
			WindowsTrace.Write("Asking the running instance failed", ex);

			return true;
		}
	}

	/// <summary>Ends every other process of this app in this session.</summary>
	private static void EndOthers()
	{
		try
		{
			using var own = System.Diagnostics.Process.GetCurrentProcess();

			foreach (System.Diagnostics.Process other in System.Diagnostics.Process.GetProcessesByName(own.ProcessName))
			{
				using (other)
				{
					try
					{
						if (other.Id == own.Id || other.SessionId != own.SessionId) continue;

						// Still starting (a slow disk, an update): not hung.
						if (DateTime.Now - other.StartTime < TimeSpan.FromSeconds(30)) continue;

						other.Kill();
						other.WaitForExit(3000);
						WindowsTrace.Write($"Ended old process {other.Id}");
					}
					catch (Exception ex)
					{
						WindowsTrace.Write($"Ending old process {other.Id} failed", ex);
					}
				}
			}
		}
		catch (Exception ex)
		{
			WindowsTrace.Write("Ending the old processes failed", ex);
		}
	}

	private static async Task RedirectAndExitAsync(Microsoft.UI.Xaml.Application application,
		AppInstance keyInstance, AppActivationArguments args)
	{
		try
		{
			// Await before exiting, so the running instance can still consume the activation.
			await keyInstance.RedirectActivationToAsync(args).AsTask();
		}
		catch (Exception ex)
		{
			WindowsTrace.Write("Redirecting the activation failed", ex);
		}
		finally
		{
			application.Exit();
		}
	}
}
