using System.Collections.ObjectModel;

namespace DDjourneys.Controls;

/// <summary>
/// A card of rows (settings and similar lists): the Card look without padding, the rows one under another and a
/// hairline between every two VISIBLE rows. The rows are its XAML children: no hand-placed dividers, and no divider
/// that has to repeat the visibility of the row after it.
/// </summary>
[ContentProperty(nameof(Rows))]
public sealed partial class RowCard : Border
{
	private readonly VerticalStackLayout _stack = new();

	public RowCard()
	{
		StyleClass = ["Card"];
		Padding = 0;
		Content = _stack;
		Rows = new RowList(this);
	}

	public IList<View> Rows { get; }

	// Rows sit at the even places of the stack, the dividers between them at the odd ones.
	private void Append(View row)
	{
		if (_stack.Count > 0) _stack.Add(new BoxView { StyleClass = ["Divider"] });

		_stack.Add(row);
		row.PropertyChanged += (_, e) =>
		{
			if (e.PropertyName == IsVisibleProperty.PropertyName) Arrange();
		};
		Arrange();
	}

	private void Arrange()
	{
		bool shownBefore = false;

		for (int i = 0; i < _stack.Count; i += 2)
		{
			bool shown = ((View)_stack[i]).IsVisible;

			if (i > 0) ((View)_stack[i - 1]).IsVisible = shown && shownBefore;

			shownBefore |= shown;
		}
	}

	private sealed class RowList(RowCard owner) : Collection<View>
	{
		protected override void InsertItem(int index, View item)
		{
			base.InsertItem(index, item);
			owner.Append(item);
		}
	}
}
