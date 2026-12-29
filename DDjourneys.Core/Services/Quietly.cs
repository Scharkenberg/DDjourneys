namespace DDjourneys.Core.Services;

/// <summary>
/// Waits that end without an exception when they are cancelled: stopping a debounce, a poll loop or a page's timer is
/// normal flow.
/// </summary>
public static class Quietly
{
	/// <summary>Waits <paramref name="delay"/>; false when <paramref name="cancellationToken"/> ended the wait.</summary>
	public static async Task<bool> DelayAsync(TimeSpan delay, CancellationToken cancellationToken)
	{
		await Task.Delay(delay, cancellationToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);

		return !cancellationToken.IsCancellationRequested;
	}
}
