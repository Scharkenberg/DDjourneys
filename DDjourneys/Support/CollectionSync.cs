using System.Collections.ObjectModel;

namespace DDjourneys.Support;

/// <summary>
/// Brings an observable list that a <c>BindableLayout</c> shows to new contents with the least work for the layout: what
/// is the same stays (its views are not built again), what differs is replaced in place, the rest is added or removed.
/// Clearing and filling a list instead builds every row's views again on every refresh.
/// </summary>
public static class CollectionSync
{
	/// <summary>
	/// <paramref name="target"/> reads like <paramref name="source"/> afterwards. A row that left is taken out, a row
	/// that moved is moved, a new one is put in and a changed one replaced; every other row stays untouched. Compared
	/// position by position a single new row at the front (the latest search) or a departed one would shift all others
	/// onto a different neighbour, and the whole list would be built again.
	/// </summary>
	public static void Merge<T>(ObservableCollection<T> target, IReadOnlyList<T> source, Func<T, T, bool> same)
	{
		for (int i = 0; i < source.Count;)
		{
			if (i < target.Count && !same(target[i], source[i]))
			{
				bool stays = Later(source, i, next => same(target[i], next)) >= 0;
				int below = Later(target, i, shown => same(shown, source[i]));

				if (!stays && below >= 0)
				{
					// The next row wanted stands further down and this one has left: look at the place again.
					target.RemoveAt(i);

					continue;
				}

				if (!stays) target[i] = source[i];
				else if (below >= 0) target.Move(below, i);
				else target.Insert(i, source[i]);
			}
			else if (i >= target.Count)
			{
				target.Add(source[i]);
			}

			i++;
		}

		while (target.Count > source.Count)
		{
			target.RemoveAt(target.Count - 1);
		}
	}

	/// <summary>
	/// <paramref name="target"/> reads like <paramref name="source"/> afterwards, position by position. A replaced row of the
	/// same template keeps its views and only changes what they show (MAUI 11 hands them the new binding context), so a
	/// refreshed page neither blinks nor loses its place. For rows that keep their order: a timeline, the stops of a run.
	/// </summary>
	public static void Show<T>(ObservableCollection<T> target, IReadOnlyList<T> source)
	{
		for (int i = 0; i < source.Count; i++)
		{
			if (i >= target.Count) target.Add(source[i]);
			else if (!ReferenceEquals(target[i], source[i])) target[i] = source[i];
		}

		while (target.Count > source.Count) target.RemoveAt(target.Count - 1);
	}

	/// <summary>The first row behind <paramref name="index"/> that matches, or -1.</summary>
	private static int Later<T>(IReadOnlyList<T> rows, int index, Func<T, bool> matches)
	{
		for (int i = index + 1; i < rows.Count; i++)
		{
			if (matches(rows[i])) return i;
		}

		return -1;
	}
}
