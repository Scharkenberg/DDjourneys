using System.Globalization;
using System.Text;
using DDjourneys.Core.Contract;
using DDjourneys.Localization;

namespace DDjourneys.Support.Sharing;

/// <summary>
/// The stop as text for messengers: where to meet, the geo link (also in the QR code; it works without the app) and
/// the app's own link. No MAUI types: the wording is tested.
/// </summary>
public static class StopShareText
{
	// The same text on every platform.
	private const char NewLine = '\n';

	public static string Build(StopSharePayload share, IUiStrings strings)
	{
		ExtrasStrings text = strings.Extras;
		var builder = new StringBuilder();

		builder.Append(string.Format(CultureInfo.CurrentCulture, text.ShareStopMeetAt, share.Name)).Append(NewLine);

		// A stop without coordinates has no geo link. OriginalString keeps the encoded form, so a pasted link stays one link.
		if (share.GeoLink is { } geo)
		{
			builder.Append(geo).Append(NewLine);
		}

		builder.Append(share.AppLink.OriginalString).Append(NewLine);
		builder.Append("— DDjourneys");

		return builder.ToString();
	}
}
