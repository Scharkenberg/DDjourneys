using DDjourneys.Controls;
using DDjourneys.Localization;
using DDjourneys.Support;

namespace DDjourneys.Pages;

/// <summary>
/// One disruption or network notice in full. The text is HTML: it is shown by <see cref="Controls.NoticeView"/>;
/// a tapped link is looked at first (what is it: PDF, picture, web page?) and then opened in the right place.
/// </summary>
public partial class DisruptionPage : FramedPage, IQueryAttributable
{
	private CancellationTokenSource? _link;

	public DisruptionPage()
	{
		InitializeComponent();
		Motion.Prepare(this);

		Notice.LinkTapped += OnLinkTapped;
	}

	public void ApplyQueryAttributes(IDictionary<string, object> query)
	{
		if (query.TryGetValue(Routes.DisruptionData, out object? value) && value is DisruptionRow row)
		{
			Notice.Head = HeadOf(row);
			BindingContext = row;
		}
	}

	protected override void OnAppearing()
	{
		base.OnAppearing();
		Motion.EnterPage(this);
	}

	/// <summary>What stands above the text: title, lines in their looks, kind and period.</summary>
	private static string HeadOf(DisruptionRow row) =>
		WebBridge.Json(writer =>
		{
			writer.WriteString("title", row.Title);
			writer.WriteStartArray("facts");
			writer.WriteStringValue(row.KindText);
			if (row.PeriodText is { } period) writer.WriteStringValue(period);
			if (row.AffectsRouting) writer.WriteStringValue(LocalizationService.Current.CurrentStrings.Disruptions.AffectsRouting);
			writer.WriteEndArray();
			writer.WriteString("allLines", LocalizationService.Current.CurrentStrings.Departures.AllLines);
			writer.WriteStartArray("lines");

			foreach (DisruptionLineRow line in row.Lines)
			{
				ChipLook look = line.Look;
				CornerRadius c = look.Corners;

				writer.WriteStartObject();
				writer.WriteString("name", line.Name);
				writer.WriteString("fill", look.Fill.ToRgbaHex());
				writer.WriteString("text", look.Text.ToRgbaHex());
				writer.WriteString("rim", look.Stroke.ToRgbaHex());
				writer.WriteString("corners", FormattableString.Invariant($"{c.TopLeft}px {c.TopRight}px {c.BottomRight}px {c.BottomLeft}px"));
				writer.WriteEndObject();
			}

			writer.WriteEndArray();
		});

	protected internal override void OnLeftUnseen()
	{
		_link?.Cancel();
		base.OnLeftUnseen();
	}

	protected override void OnNavigatedFrom(NavigatedFromEventArgs args)
	{
		base.OnNavigatedFrom(args);

		if (PageTeardown.IsLeavingForGood(args, this))
		{
			_link?.Cancel();
		}
	}

	private void OnLinkTapped(object? sender, Uri uri)
	{
		// Raised from the WebView's request thread: hop to the UI thread before touching any view.
		Dispatcher.Dispatch(async () => await HandleLinkAsync(uri));
	}

	private async Task HandleLinkAsync(Uri uri)
	{
		_link?.Cancel();

		var cts = new CancellationTokenSource();
		_link = cts;

		Status.IsVisible = false;
		Busy.IsVisible = true;
		Busy.IsRunning = true;

		try
		{
			string? problem = await NoticeLinks.OpenAsync(uri, Notice.ShowImageAsync,
				LocalizationService.Current.CurrentStrings.Extras.NoticeLinkFailed, cts.Token);

			if (problem is not null && !cts.IsCancellationRequested)
			{
				Status.Text = problem;
				Status.IsVisible = true;
			}
		}
		finally
		{
			if (ReferenceEquals(_link, cts))
			{
				Busy.IsRunning = false;
				Busy.IsVisible = false;
			}
		}
	}
}
