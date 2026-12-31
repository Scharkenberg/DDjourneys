using CoreGraphics;
using DDjourneys.Contract;
using DDjourneys.Controls;
using DDjourneys.Core.Diagnostics;
using DDjourneys.Core.Models;
using DDjourneys.Core.Tracking;
using DDjourneys.Core.Tracking.Live;
using DDjourneys.Pages;
using Foundation;
using UIKit;

namespace DDjourneys.Support;

/// <summary>
/// Walks through the app in a simulator, from inside: only in a build with -p:Tour=true (.github/workflows/ios-simulators.yml).
/// Asks tour.sh for a picture at every stop, through a file, and names the texts that are cut off. Driven from outside, by an
/// Xcode UI test, it hung the runner twice.
/// </summary>
internal static class Tour
{
	private static readonly string Ask = Path.Combine(FileSystem.CacheDirectory, "tour-ask");

	private static string _pass = string.Empty;
	private static bool _sideways;
	private static Journey? _journey;

	/// <summary>On the main thread only: asked from another one before the window stood, the shell threw, and the walk never began.</summary>
	public static void Start() => MainThread.BeginInvokeOnMainThread(async () =>
	{
		try
		{
			while (Application.Current?.Windows is not [{ Page: Shell { CurrentPage.IsLoaded: true } }, ..]) await Task.Delay(200);

			await Task.Delay(2500);
			Note("begins");
			await RunAsync();
		}
		catch (Exception ex)
		{
			Note($"ended: {ex}");
			await Tell("end");
		}
	});

	/// <summary>TOUR names the passes: "upright:all sideways:key sideways+dark:key large:key w375:key".</summary>
	private static async Task RunAsync()
	{
		foreach (string pass in (Environment.GetEnvironmentVariable("TOUR") ?? "upright:all").Split(' '))
		{
			string[] parts = pass.Split(':');
			string[] looks = parts[0].Split('+');

			_pass = parts[0];

			await Step("look", async () =>
			{
				if (looks.Contains("dark")) await Tell("ui appearance dark");
				if (looks.Contains("large")) await Tell("ui content_size accessibility-large");
				// The app looks these up when it becomes active; the simulator changes them under it.
				SystemAccessibility.Refresh();
				if (looks.Contains("sideways")) await TurnAsync(true);

				foreach (string look in looks.Where(look => look[0] == 'w')) await ResizeAsync(double.Parse(look[1..]));
			});

			await WalkAsync(all: parts[^1] == "all");

			await Step("look back", async () =>
			{
				if (looks.Contains("dark")) await Tell("ui appearance light");
				if (looks.Contains("large")) await Tell("ui content_size large");
				SystemAccessibility.Refresh();
				if (looks.Contains("sideways")) await TurnAsync(false);
				if (looks.Any(look => look[0] == 'w')) await ResizeAsync(0);
			});
		}

		await Step("end", () => Service<IJourneyTracker>().DeleteAllAsync());
		await Tell("end");
	}

	private static async Task WalkAsync(bool all)
	{
		await Step("planner", async () =>
		{
			await TabRoots.OpenAsync(Routes.Plan);
			await Task.Delay(1000);
			await ShotAsync("planner");
			ContractEntry.SubmitUri($"ddjourneys://plan?from=Hauptbahnhof&to=Hellerau&search=0&ref={_pass.Replace('+', '-')}");
			await Task.Delay(3000);
			await ShotAsync("planner-filled");
			if (all) await EndsAsync("planner");
		});

		await Step("search", async () =>
		{
			Model<PlanViewModel>()!.PickToCommand.Execute(null);
			await Until(() => Model<PlaceSearchViewModel>() is not null);
			await Task.Delay(1500);
			if (all) await ShotAsync("search");
			Model<PlaceSearchViewModel>()!.Query = "Post";
			await Task.Delay(3000);
			await ShotAsync("search-typed");
			await Panes.ReturnAsync(Model<PlaceSearchViewModel>()!);
			await Task.Delay(800);
		});

		await Step("results", async () =>
		{
			Model<PlanViewModel>()!.SearchCommand.Execute(null);
			await Until(() => Model<ResultsViewModel>() is { IsLoading: false, IsPaging: false, Items.Count: > 0 });
			await Task.Delay(1000);
			await ShotAsync("results");
			await InsetsAsync();
			if (all) await EndsAsync("results");

			// The one with the most to show.
			ResultsViewModel results = Model<ResultsViewModel>()!;
			_journey = results.Items.MaxBy(item => item.Journey.Legs.Count)!.Journey;
			results.OpenJourneyCommand.Execute(_journey);
		});

		await Step("journey", async () =>
		{
			await Until(() => Model<JourneyViewModel>() is { Rows.Count: > 0 });
			await Task.Delay(3000);
			await ShotAsync("journey");
			if (!all) return;

			JourneyViewModel journey = Model<JourneyViewModel>()!;

			if (journey.Rows.OfType<LegRow>().FirstOrDefault(row => row.HasIntermediates) is { } ride) journey.ToggleStopsCommand.Execute(ride);
			if (journey.Rows.OfType<WalkPathRow>().FirstOrDefault(row => row.HasDirections) is { } walk) journey.ToggleDirectionsCommand.Execute(walk);
			journey.ToggleFaresCommand.Execute(null);
			await Task.Delay(3000);
			await ShotAsync("journey-open");
			await EndsAsync("journey");

			journey.OpenMapCommand.Execute(null);
			await Task.Delay(9000);
			await ShotAsync("journey-map");
		});

		await Step("followed", async () =>
		{
			if (_journey is null) return;

			await TabRoots.OpenAsync(Routes.Plan);
			if (Service<IJourneyTracker>().Find(_journey) is null) await JourneyFollowing.FollowAsync(Service<IJourneyTracker>(), _journey, null);
			await Panes.GoToAsync(Routes.Tracked, []);
			await Until(() => Model<TrackedJourneysViewModel>() is { HasItems: true });
			await Task.Delay(1500);
			await ShotAsync("followed");
			if (!all) return;

			Model<TrackedJourneysViewModel>()!.ToggleExpandedCommand.Execute(Model<TrackedJourneysViewModel>()!.Sections.First(section => section.Items.Count > 0).Items[0]);
			await Task.Delay(1000);
			await EndsAsync("followed");
		});

		await Step("departures", async () =>
		{
			await TabRoots.OpenAsync(Routes.Plan);
			ContractEntry.SubmitUri($"ddjourneys://departures?at=Postplatz&ref={_pass.Replace('+', '-')}");
			await Until(() => Model<DeparturesViewModel>() is { Rows.Count: > 0 });
			await Task.Delay(1500);
			await ShotAsync("departures");
			if (!all) return;

			await EndsAsync("departures");
			Model<DeparturesViewModel>()!.OpenRunCommand.Execute(Model<DeparturesViewModel>()!.Rows[0]);
			await Until(() => Model<RunViewModel>() is { Rows.Count: > 0 });
			await Task.Delay(1500);
			await ShotAsync("run");
		});

		await Step("disruptions", async () =>
		{
			await TabRoots.OpenAsync(Routes.Plan);
			await Panes.GoToAsync(Routes.Disruptions, []);
			await Until(() => Model<DisruptionsViewModel>() is { Rows.Count: > 0 });
			await Task.Delay(1500);
			await ShotAsync("disruptions");
			if (!all) return;

			Model<DisruptionsViewModel>()!.OpenCommand.Execute(Model<DisruptionsViewModel>()!.Rows[^1]);
			await Task.Delay(3000);
			await ShotAsync("disruption");
		});

		await Step("map", async () =>
		{
			await TabRoots.OpenAsync(Routes.Plan);
			ContractEntry.SubmitUri($"ddjourneys://map?at=Postplatz&ref={_pass.Replace('+', '-')}");
			await Task.Delay(10000);
			await ShotAsync("map");
		});

		await Step("settings", async () =>
		{
			await TabRoots.OpenAsync(Routes.Settings);
			await Task.Delay(1500);
			await ShotAsync("settings");
			if (!all) return;

			await EndsAsync("settings");

			foreach (string route in (string[])[Routes.Appearance, Routes.Routing, Routes.StartSettings, Routes.Providers, Routes.About, Routes.Vehicles, Routes.NetworkMap])
			{
				await TabRoots.OpenAsync(Routes.Settings);
				await Panes.GoToAsync(route, []);
				await Task.Delay(route == Routes.NetworkMap ? 12000 : 2500);
				await ShotAsync(route);
				if (route == Routes.Appearance) await EndsAsync(route);
			}
		});

		await TabRoots.OpenAsync(Routes.Plan);
	}

	// ---------------------------------------------------------------- the look

	private static UIWindow Window => ((UIWindowScene)UIApplication.SharedApplication.ConnectedScenes.AnyObject!).Windows[0];

	private static async Task TurnAsync(bool sideways)
	{
		Window.WindowScene!.RequestGeometryUpdate(
			new UIWindowSceneGeometryPreferencesIOS(sideways ? UIInterfaceOrientationMask.LandscapeRight : UIInterfaceOrientationMask.Portrait),
			error => Note($"not turned: {error.LocalizedDescription}"));

		await Task.Delay(2500);

		_sideways = Window.WindowScene!.EffectiveGeometry.InterfaceOrientation is UIInterfaceOrientation.LandscapeLeft or UIInterfaceOrientation.LandscapeRight;
		Note($"window {Window.Bounds.Width}x{Window.Bounds.Height}, safe area {Window.SafeAreaInsets}");
	}

	/// <summary>A window beside another on the iPad: the app's window takes only so much of the screen (0: all of it).</summary>
	private static async Task ResizeAsync(double width)
	{
		CGRect screen = Window.WindowScene!.Screen.Bounds;

		Window.Frame = new CGRect(0, 0, width > 0 ? width : screen.Width, screen.Height);

		await Task.Delay(1500);
		Note($"window {Window.Bounds.Width}x{Window.Bounds.Height}");
	}

	// ---------------------------------------------------------------- pictures

	/// <summary>The page's middle and end.</summary>
	private static async Task EndsAsync(string name)
	{
		if (Scroller() is not { } scroller) return;

		double end = scroller.ContentSize.Height + scroller.AdjustedContentInset.Bottom - scroller.Bounds.Height;

		if (end > scroller.Bounds.Height * 0.7)
		{
			scroller.SetContentOffset(new CGPoint(0, end / 2), false);
			await Task.Delay(700);
			await ShotAsync($"{name}-middle");
			end = scroller.ContentSize.Height + scroller.AdjustedContentInset.Bottom - scroller.Bounds.Height;
		}

		scroller.SetContentOffset(new CGPoint(0, end), false);
		await Task.Delay(700);
		await ShotAsync($"{name}-end");
	}

	/// <summary>What scrolls down on the page opened last.</summary>
	private static UIScrollView? Scroller()
	{
		if (Shell.Current?.CurrentPage is not PanePage host) return null;

		PanePage page = host.PageAt(host.PaneCount);
		VisualElement content = host.PaneCount > 0 && page.LentContent is { } lent ? lent : page;

		return content.Handler?.PlatformView is UIView view
			? Under(view).OfType<UIScrollView>().FirstOrDefault(each => each.ContentSize.Height + each.AdjustedContentInset.Bottom > each.Bounds.Height + 20 && each.Superview is not WebKit.WKWebView)
			: null;
	}

	private static IEnumerable<UIView> Under(UIView view)
	{
		if (view.Hidden || view.Alpha < 0.02) yield break;

		yield return view;

		foreach (UIView child in view.Subviews)
		{
			foreach (UIView each in Under(child)) yield return each;
		}
	}

	/// <summary>Why the list of results starts under the header: who above it knows of the safe area, and which behaviour uses it.</summary>
	private static async Task InsetsAsync()
	{
		foreach (UICollectionView list in Under(Window).OfType<UICollectionView>())
		{
			void Tell(string when) => Note($"list {when}: {list.ContentInsetAdjustmentBehavior}, offset {list.ContentOffset.Y:F1}, adjusted {list.AdjustedContentInset}, content {list.ContentInset}, height {list.ContentSize.Height:F0} of {list.Bounds.Height:F0}, bounces {list.AlwaysBounceVertical}, delegate {list.Delegate?.GetType().Name}");

			for (UIResponder? each = list; each is not null and not UIWindow; each = each.NextResponder)
			{
				if (each is UIView view) Note($"  {view.GetType().Name} {view.Class.Name} {view.Frame} safe {view.SafeAreaInsets}");
				if (each is UIViewController controller) Note($"  = {controller.GetType().Name} in {controller.ParentViewController?.GetType().Name ?? "none"}, adds {controller.AdditionalSafeAreaInsets}");
			}

			Tell("as found");

			foreach (UIScrollViewContentInsetAdjustmentBehavior behavior in (UIScrollViewContentInsetAdjustmentBehavior[])[UIScrollViewContentInsetAdjustmentBehavior.Always, UIScrollViewContentInsetAdjustmentBehavior.Never, UIScrollViewContentInsetAdjustmentBehavior.Automatic])
			{
				list.ContentInsetAdjustmentBehavior = behavior;
				await Task.Delay(300);
				Tell("then");
			}
		}
	}

	private static async Task ShotAsync(string name)
	{
		foreach (UILabel label in Under(Window).OfType<UILabel>())
		{
			if (label.Text is not { Length: > 0 } text || label.Bounds.Width <= 0) continue;

			CGSize wanted = label.SizeThatFits(new CGSize(label.Lines == 1 ? 9999 : label.Bounds.Width, 9999));

			if (wanted.Width > label.Bounds.Width + 1 || wanted.Height > label.Bounds.Height + 1)
			{
				Note($"cut in {name}: \"{text}\" {label.Bounds.Width:F0}x{label.Bounds.Height:F0}, wants {wanted.Width:F0}x{wanted.Height:F0}");
			}
		}

		await Tell($"shot {_pass}-{name} {(_sideways ? 1 : 0)}");
	}

	/// <summary>Hands tour.sh a line and waits until it is done with it.</summary>
	private static async Task Tell(string line)
	{
		File.WriteAllText(Ask + ".new", line);
		File.Move(Ask + ".new", Ask, true);

		for (int i = 0; i < 1200 && File.Exists(Ask); i++) await Task.Delay(50);
	}

	private static void Note(string text) => DiagnosticLog.Write($"[Tour] {_pass}: {text}");

	/// <summary>A stop that fails is named, and the next one follows.</summary>
	private static async Task Step(string name, Func<Task> step)
	{
		try
		{
			Note(name);
			await step();
		}
		catch (Exception ex)
		{
			Note($"{name} failed: {ex}");
			await ShotAsync($"{name}-failed");
		}
	}

	private static async Task Until(Func<bool> done)
	{
		for (int i = 0; i < 100 && !done(); i++) await Task.Delay(200);

		if (!done()) throw new TimeoutException();
	}

	private static T Service<T>() where T : class => IPlatformApplication.Current!.Services.GetRequiredService<T>();

	/// <summary>The view model of the page opened last that has one of this kind.</summary>
	private static T? Model<T>() where T : class
	{
		if (Shell.Current?.CurrentPage is not PanePage host) return null;

		for (int i = host.PaneCount; i >= 0; i--)
		{
			if (host.PageAt(i).BindingContext is T model) return model;
		}

		return null;
	}

	/// <summary>The system's question would stand in every picture after it.</summary>
	internal sealed class NoQuestions : INotificationAccess
	{
		public Task<bool> CanNotifyAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);

		public Task RequestAsync() => Task.CompletedTask;
	}
}
