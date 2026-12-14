using DDjourneys.Core.Api;
using DDjourneys.Localization;

namespace DDjourneys.Support;

/// <summary>
/// What a failure reads like on the screen. An exception's own message is written for a log - English,
/// technical, sometimes the start of a server's answer - and is not what a passenger should be told:
/// they get the app's own words in their language, and the cause on top only while "technical details"
/// is on. The one exception is a message the provider itself wrote for the passenger (an
/// <see cref="ApiException"/> without a status code, "no connection found for this time"): shown as it is.
/// </summary>
public static class UserError
{
	public static string Text(Exception exception, bool technical = false)
	{
		ArgumentNullException.ThrowIfNull(exception);

		if (exception is ApiException { StatusCode: null, Message.Length: > 0 } provider)
		{
			return provider.Message;
		}

		CommonStrings strings = LocalizationService.Current.CurrentStrings.Common;

		string text =
			// IOException: a connection that broke while an answer was read (HttpIOException), or a socket.
			exception is ApiException or HttpRequestException or TimeoutException or IOException
				or System.Net.WebSockets.WebSocketException
				? strings.CouldNotReachService
				: strings.SomethingWentWrong;

		if (!technical)
		{
			return text;
		}

		string detail = exception is ApiException api ? api.Detail : exception.Message;

		return string.IsNullOrWhiteSpace(detail)
			? text
			: $"{text}\n{detail}";
	}
}
