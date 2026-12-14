using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace DDjourneys.Localization;

public sealed partial class LocalizationPack : INotifyPropertyChanged
{

	public LocalizationPack(
		string code,
		string displayName,
		IUiStrings strings)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(code);
		ArgumentException.ThrowIfNullOrWhiteSpace(displayName);
		ArgumentNullException.ThrowIfNull(strings);

		Code = code;
		DisplayName = displayName;
		Strings = strings;
	}

	public event PropertyChangedEventHandler? PropertyChanged;

	public string Code { get; }

	public string DisplayName { get; }

	public IUiStrings Strings { get; }

	public bool IsSelected
	{
		get;
		internal set
		{
			if (field == value)
			{
				return;
			}

			field = value;
			OnPropertyChanged();
		}
	}

	private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
	{
		PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
	}
}