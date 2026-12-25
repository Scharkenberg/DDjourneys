namespace DDjourneys.Support;

/// <summary>One selectable row of a <see cref="ChoiceGroup"/> (radio-list style, tick on the selected row).</summary>
public sealed partial class ChoiceOption : ObservableObject
{
	private readonly ChoiceGroup _group;
	private readonly Func<string> _title;

	internal ChoiceOption(ChoiceGroup group, int code, Func<string> title)
	{
		_group = group;
		_title = title;
		Code = code;

		SelectCommand = new Command(() => _group.Select(this));
	}

	public int Code { get; }

	public string Title => _title();

	public bool IsSelected { get; internal set => SetProperty(ref field, value); }

	public Command SelectCommand { get; }

	internal void RefreshTitle() => OnPropertyChanged(nameof(Title));
}

/// <summary>A single-choice setting over a fixed set of values, written through on selection.</summary>
public sealed class ChoiceGroup
{
	private readonly Func<int> _get;
	private readonly Action<int> _set;

	/// <summary>One row per value, in the order given; a stored value that is not among them selects no row.</summary>
	public static ChoiceGroup Of<T>(Func<T> get, Action<T> set, params (T Value, Func<string> Title)[] options) =>
		new(options.Select((option, index) => (index, option.Title)), () =>
		{
			T now = get();
			return Array.FindIndex(options, option => EqualityComparer<T>.Default.Equals(option.Value, now));
		}, index => set(options[index].Value));

	private ChoiceGroup(IEnumerable<(int Code, Func<string> Title)> options, Func<int> get, Action<int> set)
	{
		_get = get;
		_set = set;

		Options =
			(List<ChoiceOption>)
			[.. options.Select(
				option => new ChoiceOption(this, option.Code, option.Title))];

		Refresh();
	}

	public IReadOnlyList<ChoiceOption> Options { get; }

	internal void Select(ChoiceOption option)
	{
		_set(option.Code);
		Refresh();
	}

	/// <summary>Re-reads the stored value and the (possibly re-localized) titles.</summary>
	public void Refresh()
	{
		int current = _get();

		foreach (ChoiceOption option in Options)
		{
			option.IsSelected = option.Code == current;
			option.RefreshTitle();
		}
	}
}

/// <summary>A switch row bound to a stored value.</summary>
/// <param name="write">Stores the value; a value it refuses snaps the switch back.</param>
public sealed partial class ToggleOption(Func<string> title, Func<bool> read, Action<bool> write) : ObservableObject
{
	public string Title => title();

	public bool IsOn
	{
		get => read();
		set
		{
			write(value);

			// Always notify: a refused change snaps the switch back.
			OnPropertyChanged();
		}
	}

	public void Refresh() => Notify(nameof(Title), nameof(IsOn));
}
