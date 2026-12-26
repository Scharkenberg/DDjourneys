namespace DDjourneys.Support;

/// <summary>
/// A dispatcher timer that cannot keep its page alive. On Android MAUI's <see cref="IDispatcherTimer"/> posts a Java
/// runnable whose managed peer is a strong handle for as long as the timer exists, so a <c>Tick</c> handler that
/// captures a page kept every page that ever had a timer (a heap dump after leaving 15 journey pages: all 15 held by
/// runnable &gt; DispatcherTimer &gt; Tick &gt; page, also after forced collections). Here the timer knows this object
/// only weakly and stops itself once it is gone; the page holds the tick strongly through this object.
/// </summary>
public sealed class PageTimer
{
	private readonly IDispatcherTimer _timer;
	private readonly Action _tick;

	public PageTimer(IDispatcher dispatcher, TimeSpan interval, Action tick)
	{
		_tick = tick;
		_timer = dispatcher.CreateTimer();
		_timer.Interval = interval;

		// The handler captures neither this object nor the tick: only a weak way back and the timer itself.
		var self = new WeakReference<PageTimer>(this);
		IDispatcherTimer timer = _timer;

		_timer.Tick += (_, _) =>
		{
			if (self.TryGetTarget(out PageTimer? owner))
			{
				owner._tick();
			}
			else
			{
				timer.Stop();
			}
		};
	}

	public bool IsRunning => _timer.IsRunning;

	public TimeSpan Interval { get => _timer.Interval; set => _timer.Interval = value; }

	public void Start() => _timer.Start();

	public void Stop() => _timer.Stop();
}
