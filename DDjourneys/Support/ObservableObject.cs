using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace DDjourneys.Support;

/// <summary>
/// Minimal base for view models.
///
/// Usage (C# 14+ field keyword):
///   public string Query { get => field; set => SetProperty(ref field, value); }
/// </summary>
public abstract class ObservableObject : INotifyPropertyChanged
{
	public event PropertyChangedEventHandler? PropertyChanged;

	protected bool SetProperty<T>(ref T storage, T value, [CallerMemberName] string? propertyName = null)
	{
		if (EqualityComparer<T>.Default.Equals(storage, value)) return false;

		storage = value;
		OnPropertyChanged(propertyName);
		return true;
	}

	/// <summary>SetProperty that also announces the properties derived from this one, when it changed.</summary>
	protected bool SetProperty<T>(ref T storage, T value, ReadOnlySpan<string> derived,
		[CallerMemberName] string? propertyName = null)
	{
		if (!SetProperty(ref storage, value, propertyName)) return false;

		Notify(derived);
		return true;
	}

	protected void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
		PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

	/// <summary>Raises the change of several properties, in order.</summary>
	protected void Notify(params ReadOnlySpan<string> propertyNames)
	{
		foreach (string name in propertyNames)
		{
			OnPropertyChanged(name);
		}
	}
}
