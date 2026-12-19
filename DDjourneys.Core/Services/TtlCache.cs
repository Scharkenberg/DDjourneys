using System.Collections.Concurrent;

namespace DDjourneys.Core.Services;

/// <summary>
/// A small time-limited cache for answers that hardly change while somebody looks at them (the lines of a stop, its
/// accessibility data): the same page asked again within the time costs no request. Only answers are stored, never failures.
/// </summary>
internal sealed class TtlCache<T>(TimeSpan lifetime, int capacity = 128)
{
	private readonly ConcurrentDictionary<string, (DateTimeOffset At, T Value)> _items = new(StringComparer.Ordinal);

	public bool TryGet(string key, out T value)
	{
		if (_items.TryGetValue(key, out (DateTimeOffset At, T Value) item)
			&& DateTimeOffset.UtcNow - item.At < lifetime)
		{
			value = item.Value;

			return true;
		}

		value = default!;

		return false;
	}

	public void Set(string key, T value)
	{
		if (_items.Count >= capacity)
		{
			_items.Clear();
		}

		_items[key] = (DateTimeOffset.UtcNow, value);
	}

	/// <summary>The kept answer, else <paramref name="fetch"/>'s, kept when <paramref name="keep"/> says so (a null key keeps nothing).</summary>
	public async Task<T> GetOrFetchAsync(string? key, Func<Task<T>> fetch, Func<T, bool> keep)
	{
		if (key is not null && TryGet(key, out T cached))
		{
			return cached;
		}

		T found = await fetch().ConfigureAwait(false);

		if (key is not null && keep(found))
		{
			Set(key, found);
		}

		return found;
	}

	public void Clear() => _items.Clear();
}
