using System.Collections.ObjectModel;
using System.Collections.Specialized;
using DDjourneys.Support;

namespace DDjourneys.Tracking.Tests;

/// <summary>A list on screen reaches its new contents without rebuilding the rows that stay.</summary>
public class CollectionSyncTests
{
	[Theory]
	[InlineData("ABC", "NABC", 1)]
	[InlineData("ABC", "CAB", 1)]
	[InlineData("ABC", "BC", 0)]
	[InlineData("ABCD", "BDE", 1)]
	[InlineData("ABC", "AXC", 1)]
	[InlineData("ABC", "ABC", 0)]
	[InlineData("", "AB", 2)]
	[InlineData("ABC", "", 0)]
	public void OnlyTheRowsThatDifferAreBuilt(string shown, string wanted, int built)
	{
		ObservableCollection<char> rows = [.. shown];
		int count = 0;

		rows.CollectionChanged += (_, e) =>
		{
			if (e.Action is not NotifyCollectionChangedAction.Remove) count++;
		};

		CollectionSync.Merge(rows, [.. wanted], static (a, b) => a == b);

		Assert.Equal(wanted, new string([.. rows]));
		Assert.Equal(built, count);
	}

	/// <summary>A refreshed page keeps the views of every row that has a successor: replaced, never taken out and put in.</summary>
	[Theory]
	[InlineData("ABC", "XYZ", 3, 0, 0)]
	[InlineData("ABC", "XYZQ", 3, 1, 0)]
	[InlineData("ABC", "X", 1, 0, 2)]
	[InlineData("", "AB", 0, 2, 0)]
	public void ARefreshReplacesInPlace(string shown, string wanted, int replaced, int added, int removed)
	{
		ObservableCollection<char> rows = [.. shown];
		List<NotifyCollectionChangedAction> actions = [];

		rows.CollectionChanged += (_, e) => actions.Add(e.Action);

		CollectionSync.Show(rows, [.. wanted]);

		Assert.Equal(wanted, new string([.. rows]));
		Assert.Equal(replaced, actions.Count(action => action is NotifyCollectionChangedAction.Replace));
		Assert.Equal(added, actions.Count(action => action is NotifyCollectionChangedAction.Add));
		Assert.Equal(removed, actions.Count(action => action is NotifyCollectionChangedAction.Remove));
	}

	[Fact]
	public void AnyListReachesAnyOther()
	{
		var random = new Random(7);

		for (int round = 0; round < 2000; round++)
		{
			ObservableCollection<int> rows = [.. Row()];
			int[] wanted = Row();

			CollectionSync.Merge(rows, wanted, static (a, b) => a == b);

			Assert.Equal(wanted, rows);
		}

		int[] Row() => [.. Enumerable.Range(0, random.Next(0, 9)).Select(_ => random.Next(0, 12))];
	}
}
