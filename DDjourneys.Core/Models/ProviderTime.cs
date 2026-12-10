namespace DDjourneys.Core.Models;

/// <summary>The wall clock of the providers (VVO, TRIAS: Dresden): one zone lookup for every place that needs it.</summary>
public static class ProviderTime
{
	private static readonly Lazy<TimeZoneInfo> LazyZone =
		new(
			() =>
			{
				foreach (string id in new[] { "Europe/Berlin", "W. Europe Standard Time" })
				{
					try
					{
						return TimeZoneInfo.FindSystemTimeZoneById(id);
					}
					catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException)
					{
					}
				}

				return TimeZoneInfo.Local;
			});

	public static TimeZoneInfo Zone => LazyZone.Value;

	/// <summary>The same instant with the provider's offset (a parsed "+00:00" becomes "+01:00"/"+02:00").</summary>
	public static DateTimeOffset Local(DateTimeOffset value) =>
		TimeZoneInfo.ConvertTime(value, Zone);
}
