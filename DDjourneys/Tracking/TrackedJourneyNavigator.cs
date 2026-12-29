using DDjourneys.Core.Diagnostics;
using DDjourneys.Pages;
using DDjourneys.Support;

namespace DDjourneys.Tracking;

/// <summary>
/// Brings the overview of followed journeys into view, optionally focused on one plan. Platform
/// entry points (a tapped notification, a link from another app) only <see cref="Request"/>; the
/// request is delivered once the UI is ready, which on a cold start can take a moment.
/// </summary>
public sealed class TrackedJourneyNavigator
{
	private static readonly TimeSpan RetryDelay = TimeSpan.FromMilliseconds(250);

	/// <summary>Two minutes of tries; a request that is still pending is delivered by the next call.</summary>
	private const int MaxAttempts = 480;

	private readonly Lock _gate = new();
	private string? _pending;
	private bool _delivering;

	/// <summary>Remembers the wish; a later request replaces an undelivered one.</summary>
	/// <param name="planId">The plan to focus; null or empty opens the overview without focus.</param>
	public void Request(string? planId)
	{
		lock (_gate)
		{
			_pending = planId ?? string.Empty;
		}
	}

	/// <summary>Delivers a pending request, waiting for the shell if necessary. Never throws.</summary>
	public async Task DeliverAsync()
	{
		lock (_gate)
		{
			if (_delivering || _pending is null) return;

			_delivering = true;
		}

		// Bounded: a start that never gets a window (a headless start) must not wait for ever.
		for (int attempt = 0; ; attempt++)
		{
			string? planId;

			lock (_gate)
			{
				planId = _pending;

				// Given up under the lock that decides who delivers, so that a request made meanwhile is not left behind.
				if (planId is null || attempt == MaxAttempts)
				{
					_delivering = false;

					return;
				}
			}

			bool delivered = false;

			try
			{
				delivered = await MainThread.InvokeOnMainThreadAsync(() => TryNavigateAsync(planId));
			}
			catch (Exception ex)
			{
				// The shell was busy with another navigation: tried again like a shell that is not there yet.
				DiagnosticLog.Write($"Opening the followed journeys failed, trying again: {ex.Message}");
			}

			if (!delivered)
			{
				await Task.Delay(RetryDelay);

				continue;
			}

			lock (_gate)
			{
				if (_pending == planId) _pending = null;
			}
		}
	}

	private static async Task<bool> TryNavigateAsync(string planId)
	{
		if (Shell.Current is not { CurrentPage: PanePage front }) return false;

		string? focus = planId.Length == 0 ? null : planId;

		for (int index = front.PaneCount; index >= 0; index--)
		{
			if (front.PageAt(index) is not TrackedJourneysPage page) continue;

			// Out of sight behind deeper panes: those close.
			if (front.PaneCount - index >= front.Capacity) front.CloseFrom(index + 1);

			page.Focus(focus);

			return true;
		}

		await Panes.GoToAsync(Routes.Tracked,
			new ShellNavigationQueryParameters { [Routes.FocusPlan] = focus ?? string.Empty });

		return true;
	}
}
