namespace DDjourneys.Support;

/// <summary>
/// The last few answers of the session by what was asked, each with its time: what a page shows when it cannot ask.
/// The oldest goes when a new one has no room.
/// </summary>
public sealed class Recent<T>(int most = 10)
{
	private readonly Lock _gate = new();
	private readonly List<(string Key, DateTimeOffset At, T Value)> _kept = [];

	public void Keep(string key, T value)
	{
		lock (_gate)
		{
			_kept.RemoveAll(kept => kept.Key == key);
			if (_kept.Count >= most) _kept.RemoveAt(0);
			_kept.Add((key, DateTimeOffset.UtcNow, value));
		}
	}

	public bool TryGet(string key, out DateTimeOffset at, [System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out T value)
	{
		lock (_gate)
		{
			int index = _kept.FindIndex(kept => kept.Key == key);

			at = index >= 0 ? _kept[index].At : default;
			value = index >= 0 ? _kept[index].Value : default;

			return index >= 0;
		}
	}
}
