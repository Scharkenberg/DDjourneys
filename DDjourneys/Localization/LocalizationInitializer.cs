using DDjourneys.Support;

namespace DDjourneys.Localization;

public static class LocalizationInitializer
{
	public static void Initialize(AppSettings settings)
	{
		LocalizationService localization = LocalizationService.Current;

		localization.Register(new LocalizationPack("en", "English", static () => new EnglishUiStrings()));

		localization.Register(new LocalizationPack("de", "Deutsch", static () => new GermanUiStrings()));

		localization.Register(new LocalizationPack("cs", "Čeština", static () => new CzechUiStrings()));

		if (!localization.TrySetLanguage(settings.LanguageCode))
		{
			localization.SetLanguage("en");
		}
	}
}