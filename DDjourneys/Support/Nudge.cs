namespace DDjourneys.Support;

/// <summary>
/// The few distances that differ on iOS, whose lines of text are lower. Named here and not as {OnPlatform} in XAML: on
/// Windows that one is worked out at run time, by reflection, which Native AOT does not promise to keep.
/// </summary>
public static class Nudge
{
#if IOS
	private const bool Ios = true;
#else
	private const bool Ios = false;
#endif
#if ANDROID
	private const bool Android = true;
#else
	private const bool Android = false;
#endif

	/// <summary>The last icon button of a row in a card: its picture ends at the card's content, not its target (22 in 34).</summary>
	public static Thickness IconAtEdge { get; } = new(0, 0, -6, 0);

	// One more than up to the ring: the ring lies over the rail's end, else a rounded pixel stood open between them.
	public static double RailToRing => Ios ? 5 : 8;
	public static Thickness Ring { get; } = new(0, Ios ? 4 : 7, 0, 0);
	public static Thickness RailFromRing { get; } = new(0, Ios ? 21 : 24, 0, 0);
	public static Thickness Dot { get; } = new(0, Ios ? 7 : 8, 0, 0);
	public static Thickness OpenDot { get; } = new(0, Ios ? 9 : 10, 0, 0);
	public static Thickness StepIcon { get; } = new(0, Ios ? 0 : 2, 0, 0);
	public static Thickness StopText { get; } = new(0, Ios ? 0 : -2, 0, 0);

	/// <summary>Between the results and the buttons above and below them: Android puts the list's item spacing there too.</summary>
	public static Thickness AboveList { get; } = new(0, 0, 0, Android ? 0 : 10);
	public static Thickness OnTopOfList { get; } = new(0, Android ? 0 : 10, 0, 0);
	public static Thickness BelowList { get; } = new(0, Android ? 0 : 10, 0, 12);
}
