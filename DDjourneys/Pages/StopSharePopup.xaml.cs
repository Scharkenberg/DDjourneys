using CommunityToolkit.Maui.Extensions;
using DDjourneys.Core.Contract;
using DDjourneys.Core.Diagnostics;
using DDjourneys.Localization;
using DDjourneys.Support;
using DDjourneys.Support.Sharing;
using Location = DDjourneys.Core.Models.Location;

namespace DDjourneys.Pages;

/// <summary>
/// The share of one stop as a popup sheet: the stop's name, a QR code
/// that opens it on a map for everyone without the app, the board link to copy, and the platform share sheet for the text. The one entry for all three stop surfaces (map, board,
/// zone plan), so they can never disagree.
/// </summary>
public partial class StopSharePopup : Controls.Sheet
{
	private readonly StopSharePayload _share;
	private readonly string _text;

	private StopSharePopup(Location stop)
	{
		_share = StopShare.For(stop);
		_text = StopShareText.Build(_share, LocalizationService.Current.CurrentStrings);

		InitializeComponent();

		Subtitle = _share.Name;

		// A phone on its side showed the code alone: it gives way as far as the window asks, and the rows stand beside it.
		bool low = Narrow.IsLow;
		Parts.From = low ? 360 : double.PositiveInfinity;
		UnderCode.IsVisible = !low && _share.QrPayload is not null;

		if (low && _share.QrPayload is not null)
		{
			QrImage.WidthRequest = QrImage.HeightRequest = Math.Clamp(Math.Min(Narrow.WindowHeight - 200, Narrow.WindowWidth / 2 - 50), 140, 240);
			QrBlock.Remove(CodeCaption);
			CodeCaption.HorizontalTextAlignment = TextAlignment.Start;
			CodeCaption.Margin = new Thickness(12, 0, 12, 8);
			Links.Insert(0, CodeCaption);
		}

		if (_share.QrPayload is { } payload)
		{
			// The code exists only when the stop has coordinates; the rest of the sheet still works without it.
			string path = StopShareImage.Render(QrCode.Encode(payload));

			QrImage.Source = ImageSource.FromFile(path);
		}
		else
		{
			QrBlock.IsVisible = false;
		}
	}

	/// <summary>Shows the share of the stop as a popup over the page (or the pane host that lends it).</summary>
	public static async Task ShowAsync(Page host, Location stop)
	{
		await host.ShowPopupAsync(new StopSharePopup(stop), Controls.Sheet.Options(), CancellationToken.None);
	}

	private async void ShareClicked(object? sender, EventArgs e)
	{
		try
		{
			await FileSharing.ShareTextAsync(_text, LocalizationService.Current.CurrentStrings.Extras.ShareStop);
		}
		catch (Exception ex) { DiagnosticLog.Write($"Share stop failed:\n{ex}"); }
	}

	private async void CopyTapped(object? sender, EventArgs e)
	{
		try
		{
			// The board link alone: what a paste into a message or a note wants. OriginalString keeps
			// the encoded form, so the pasted link stays one link.
			await Clipboard.Default.SetTextAsync(_share.AppLink.OriginalString);

			CopiedLabel.IsVisible = true;
		}
		catch (Exception ex) { DiagnosticLog.Write($"Copy stop link failed:\n{ex}"); }
	}
}
