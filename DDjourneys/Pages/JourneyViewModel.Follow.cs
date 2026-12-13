using DDjourneys.Core.Diagnostics;
using System.Collections.ObjectModel;
using System.Globalization;
using DDjourneys.Contract;
using DDjourneys.Controls;
using DDjourneys.Core.Models;
using DDjourneys.Core.Providers;
using DDjourneys.Core.Providers.Abstractions;
using DDjourneys.Core.Services;
using DDjourneys.Core.Tracking;
using DDjourneys.Localization;
using DDjourneys.Support;
using DDjourneys.Support.Sharing;
using Microsoft.Maui.ApplicationModel.DataTransfer;

namespace DDjourneys.Pages;

public sealed partial class JourneyViewModel
{
	private async Task LoadFollowStateAsync(CancellationToken cancellationToken)
	{
		try
		{
			// The page's own periodic refresh, not the forced one: every opening of a journey, every return from its
			// map and every resume used to run the full sync (clock, plan list, every plan's data).
			await _tracker.PollAsync(cancellationToken);
		}
		catch (OperationCanceledException)
		{
		}
		catch (Exception ex)
		{
			// Offline: the cached watchlist is still shown.
			DiagnosticLog.Write($"Watchlist refresh failed: {ex.Message}");
		}
	}

	private void OnWatchedChanged(object? sender, EventArgs e) =>
		MainThread.BeginInvokeOnMainThread(UpdateFollowState);

	private void UpdateFollowState()
	{
		_followed = _journey is null ? null : _tracker.Find(_journey);

		OnPropertyChanged(nameof(IsFollowed));
		OnPropertyChanged(nameof(IsPaused));
		OnPropertyChanged(nameof(CanPause));
		OnPropertyChanged(nameof(CanFollow));
		OnPropertyChanged(nameof(ShowTrackingProblem));

		RefreshActions();

		TrackingStrings strings = _localization.CurrentStrings.Tracking;

		TrackingStatus =
			_followed switch
			{
				null => null,
				{ Phase: TrackingPhase.Planned or TrackingPhase.InProgress } => strings.Following,
				{ } followed => TrackedJourneysViewModel.PhaseText(followed.Phase, strings)
			};
	}

	/// <summary>The plans of everything followed for the journey on show.</summary>
	private List<string> FollowedPlanIds() =>
		_journey is null
			? []
			: JourneyFollowing.PlanIds(_tracker, _journey);

	private async Task FollowJourneyAsync()
	{
		if (_journey is null)
		{
			return;
		}

		TrackingStrings strings = _localization.CurrentStrings.Tracking;

		// An alternative to a followed journey replaces it (the service links the two, the original is hidden).
		string? replaces =
			_alternativeOf is { } original && !ReferenceEquals(original, _journey)
				? _tracker.Find(original)?.PlanId
				: null;

		await JourneyFollowing.FollowAsync(_tracker, _journey, _query, replaces);

		UpdateFollowState();

		if (!await _tracker.CanNotifyAsync())
		{
			TrackingStatus = $"{TrackingStatus} {strings.NotificationsDenied}";
		}
	}

	private async Task SetPausedAsync(bool paused)
	{
		if (_followed is null)
		{
			return;
		}

		foreach (string planId in FollowedPlanIds())
		{
			await _tracker.SetActiveAsync(planId, !paused);
		}

		UpdateFollowState();
	}

	private async Task StopFollowingAsync()
	{
		if (_followed is null)
		{
			return;
		}

		foreach (string planId in FollowedPlanIds())
		{
			await _tracker.DeleteAsync(planId);
		}

		UpdateFollowState();
	}

	private Task OpenExpertAsync() =>
		_journey is null
			? Task.CompletedTask
			: Shell.Current.GoToAsync(
				Routes.Expert,
				new Dictionary<string, object>
				{
					[Routes.JourneyData] = _journey
				});

	// Beside the journey as a pane in a wide window (see Panes).
	private Task OpenFollowedAsync() =>
		Panes.GoToAsync(Routes.Tracked, [], this);

	private void ShowTrackingError(Exception ex) =>
		TrackingStatus =
			string.Format(
				CultureInfo.CurrentCulture,
				_localization.CurrentStrings.Tracking.FollowFailed,
				UserError.Text(ex, _settings.ShowTechnicalDetails));
}
