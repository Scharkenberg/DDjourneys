using CommunityToolkit.Maui.Core;
using CommunityToolkit.Maui.Extensions;
using DDjourneys.Core.Diagnostics;

namespace DDjourneys.Controls;

/// <summary>
/// What to do with the thing just tapped, asked on a <see cref="Sheet"/>: the app's own action sheet (the platform
/// one is a grey system dialog). A few actions are rows with an icon; a longer list of short values (the stay at a
/// stopover) is one row of wrapping chips. A tap outside, or back, answers null.
/// </summary>
public sealed partial class ChoiceSheet : Sheet
{
	private readonly Page _host;
	private bool _closing;

	private ChoiceSheet(Page host, IconGlyph glyph, string title, string? detail)
	{
		_host = host;
		Glyph = glyph;
		Title = title;
		Subtitle = detail ?? string.Empty;
	}

	/// <summary>Asks with one row per action; answers the chosen text, or null.</summary>
	public static Task<string?> AskAsync(Page host, IconGlyph glyph, string title, string? detail, params (IconGlyph Glyph, string Text)[] choices)
	{
		ChoiceSheet sheet = new(host, glyph, title, detail);

		foreach ((IconGlyph icon, string text) in choices)
		{
			SectionRow row = new() { Glyph = icon, Title = text };
			row.Tapped += (_, _) => sheet.Close(text);
			sheet.Rows.Add(row);
		}

		return sheet.ShowAsync();
	}

	/// <summary>Asks with one chip per value (many short ones); answers the chosen text, or null.</summary>
	public static Task<string?> AskChipsAsync(Page host, IconGlyph glyph, string title, string? detail, string[] values)
	{
		ChoiceSheet sheet = new(host, glyph, title, detail);
		FlexLayout chips = new() { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap, AlignContent = Microsoft.Maui.Layouts.FlexAlignContent.Start, AlignItems = Microsoft.Maui.Layouts.FlexAlignItems.Start, Padding = new Thickness(8, 8, 8, 4) };

		foreach (string value in values)
		{
			chips.Children.Add(new ChipButton { Text = value, Margin = new Thickness(4, 0, 4, 8), Command = new Command(() => sheet.Close(value)) });
		}

		sheet.Rows.Add(chips);

		return sheet.ShowAsync();
	}

	private async Task<string?> ShowAsync()
	{
		IPopupResult<string?> result = await _host.ShowPopupAsync<string?>(this, Options(), CancellationToken.None);

		return result.WasDismissedByTappingOutsideOfPopup ? null : result.Result;
	}

	/// <summary>Closes once: a second tap while the sheet goes away would close a popup that is gone.</summary>
	private async void Close(string choice)
	{
		if (_closing) return;

		_closing = true;

		try
		{
			await _host.ClosePopupAsync(choice, CancellationToken.None);
		}
		catch (Exception ex) { DiagnosticLog.Write($"[Sheet] closing failed: {ex}"); }
	}
}
