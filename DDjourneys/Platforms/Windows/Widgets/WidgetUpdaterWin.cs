using System.Collections.Concurrent;
using DDjourneys.Core.Diagnostics;
using DDjourneys.Core.Widgets;
using DDjourneys.Localization;
using DDjourneys.Platforms.Windows.LiveJourney;
using DDjourneys.Support;
using DDjourneys.Support.Widgets;
using Microsoft.Windows.Widgets.Providers;

namespace DDjourneys.Platforms.Windows.Widgets;

/// <summary>
/// Fetches widget rows and hands the board a card: when a widget becomes visible or is tapped, and while it is on screen.
/// There a minute tick draws the card again from the kept rows (the countdowns move, departed rows drop out) and asks for
/// new ones when too few are left or they are old. While the board is closed nothing runs. A failed fetch keeps the old
/// rows, marked as not updated.
/// </summary>
public static class WidgetUpdaterWin
{
	/// <summary>How old the rows of a widget on screen may get.</summary>
	private static readonly TimeSpan MaxAge = TimeSpan.FromMinutes(30);

	private static readonly TimeSpan FetchLimit = TimeSpan.FromSeconds(8);

	/// <summary>The least time between two fetches the minute tick asks for.</summary>
	private static readonly TimeSpan RefillEvery = TimeSpan.FromMinutes(2);

	private static readonly Lock Gate = new();

	/// <summary>The widgets the board shows right now.</summary>
	private static readonly HashSet<string> Visible = new(StringComparer.Ordinal);

	private static readonly ConcurrentDictionary<string, bool> InFlight = new(StringComparer.Ordinal);

	/// <summary>The card last sent per widget: an unchanged card is not sent again.</summary>
	private static readonly ConcurrentDictionary<string, string> LastSent = new(StringComparer.Ordinal);

	private static readonly ConcurrentDictionary<string, DateTimeOffset> LastFetch = new(StringComparer.Ordinal);

	private static bool _ticking;

	/// <summary>The board shows the widget (or stops showing it): the process is kept and the clock runs while it shows any.</summary>
	public static void SetVisible(string id, bool visible)
	{
		lock (Gate)
		{
			if (!(visible ? Visible.Add(id) : Visible.Remove(id))) return;

			WindowsBackground.SetKeepAlive(KeepAliveReason.Widgets, Visible.Count > 0);

			if (Visible.Count == 0 || _ticking) return;

			_ticking = true;
		}

		_ = TickAsync();
	}

	/// <summary>Forgets what is kept for a widget the board removed.</summary>
	public static void Forget(string id)
	{
		SetVisible(id, false);
		LastSent.TryRemove(id, out _);
		LastFetch.TryRemove(id, out _);
		WidgetStore.Remove(id);
	}

	/// <summary>
	/// The app is built: every widget gets its card, sent even when unchanged. Fresh rows only for the ones on screen, and
	/// for one that has none yet; the others are asked for when the board opens.
	/// </summary>
	internal static void Start()
	{
		foreach (string id in WindowsWidgets.PinnedIds())
		{
			bool visible;

			lock (Gate) { visible = Visible.Contains(id); }

			if (visible || WidgetStore.LoadSnapshot(id) is null) Serve(id);
			else Render(id, WidgetStore.LoadConfig(id), force: true);
		}
	}

	/// <summary>
	/// Serves the widget from the cache at once (sent even when unchanged: the board may have lost it); asks for newer rows in
	/// the background. Before the app is built there are neither words nor services: <see cref="Start"/> makes up for it.
	/// </summary>
	public static void Serve(string id)
	{
		if (WindowsWidgets.Loader is null) return;

		WidgetConfig? config = WidgetStore.LoadConfig(id);

		Render(id, config, force: true);

		if (config is { IsComplete: true }) _ = RefreshAsync(id);
	}

	/// <summary>Fetches the rows for one widget (single flight) and sends the card.</summary>
	public static async Task RefreshAsync(string id)
	{
		if (WindowsWidgets.Loader is not { } loader) return;

		if (WidgetStore.LoadConfig(id) is not { IsComplete: true } config)
		{
			Send(id, WidgetCard.SetUp(Strings()), force: true);

			return;
		}

		if (!InFlight.TryAdd(id, true)) return;

		LastFetch[id] = DateTimeOffset.UtcNow;

		try
		{
			using var limit = new CancellationTokenSource(FetchLimit);

			// The widget shows as many rows as its size has; the row cap of the Android settings does not apply. The position is
			// the last fix: a widget cannot ask for one.
			WidgetStore.SaveSnapshot(id, await loader.LoadAsync(config with { MaxRows = 0 }, WidgetCard.RowsFor(WindowsWidgets.SizeOf(id)),
				DeviceLocator.LastFix, limit.Token).ConfigureAwait(false));
		}
		catch (Exception ex)
		{
			DiagnosticLog.Write($"Widget {id} refresh failed: {ex.Message}");

			WidgetStore.SaveSnapshot(id, (WidgetStore.LoadSnapshot(id) ?? new WidgetSnapshot()) with { IsStale = true });
		}
		finally
		{
			InFlight.TryRemove(id, out _);
		}

		// The set-up page saves with every choice: one made meanwhile is about other rows.
		if (WidgetStore.LoadConfig(id)?.ToJson() != config.ToJson())
		{
			WidgetStore.ClearSnapshot(id);
			await RefreshAsync(id).ConfigureAwait(false);

			return;
		}

		Render(id, config, force: false);
	}

	/// <summary>The card for the kept rows; the set-up card without settings or before the first rows.</summary>
	private static void Render(string id, WidgetConfig? config, bool force) =>
		Send(
			id,
			config is null || WidgetStore.LoadSnapshot(id) is not { } snapshot
				? WidgetCard.SetUp(Strings())
				: WidgetCard.For(snapshot, WindowsWidgets.SizeOf(id), Strings(), config.Title, WidgetChipImages.For),
			force);

	private static void Send(string id, WidgetCardPayload card, bool force)
	{
		if (!force
			&& LastSent.TryGetValue(id, out string? last)
			&& string.Equals(last, card.Template, StringComparison.Ordinal))
		{
			return;
		}

		try
		{
			WidgetManager.GetDefault().UpdateWidget(
				new WidgetUpdateRequestOptions(id) { Template = card.Template, Data = card.Data });

			LastSent[id] = card.Template;
		}
		catch (Exception ex)
		{
			WindowsTrace.Write("Updating the widget failed", ex);
		}
	}

	/// <summary>Just after every full minute, as long as the board shows a widget.</summary>
	private static async Task TickAsync()
	{
		while (true)
		{
			await Task.Delay(TimeSpan.FromSeconds(61 - DateTimeOffset.Now.Second)).ConfigureAwait(false);

			string[] shown;

			lock (Gate)
			{
				if (Visible.Count == 0)
				{
					_ticking = false;

					return;
				}

				shown = [.. Visible];
			}

			foreach (string id in shown)
			{
				try
				{
					Tick(id);
				}
				catch (Exception ex)
				{
					WindowsTrace.Write($"Drawing widget {id} again failed", ex);
				}
			}
		}
	}

	private static void Tick(string id)
	{
		if (WindowsWidgets.Loader is null || WidgetStore.LoadConfig(id) is not { } config) return;

		Render(id, config, force: false);

		if (!config.IsComplete || WidgetStore.LoadSnapshot(id) is not { } snapshot) return;

		TimeSpan age = LastFetch.TryGetValue(id, out DateTimeOffset last) ? DateTimeOffset.UtcNow - last : TimeSpan.MaxValue;
		bool runsOut = snapshot.IsStale || snapshot.Upcoming(DateTimeOffset.UtcNow).Count < WidgetCard.RowsFor(WindowsWidgets.SizeOf(id));

		if (age >= (runsOut ? RefillEvery : MaxAge)) _ = RefreshAsync(id);
	}

	private static WidgetCardStrings Strings()
	{
		WidgetStrings widgets = LocalizationService.Current.CurrentStrings.Widgets;

		return new WidgetCardStrings(widgets.UpdatedAt, widgets.CardRefresh, widgets.CardOpen,
			widgets.CardSetUp, widgets.RefreshFailed, widgets.CardSetUpHint, widgets.CardInMinutes,
			widgets.CardNow);
	}
}
