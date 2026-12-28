using CommunityToolkit.Maui.Core;
using CommunityToolkit.Maui.Extensions;
using DDjourneys.Core.Diagnostics;
using DDjourneys.Support;

namespace DDjourneys.Controls;

/// <summary>
/// What to do with the thing just tapped, asked on a <see cref="Sheet"/>: the app's own action sheet (the platform
/// one is a grey system dialog). A few actions are rows with an icon; a longer list of short values (the stay at a
/// stopover) is a grid of chips. A tap outside, or back, answers null.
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

		// One width for every question, all a phone has beside the popup's own rim (margin 30 and padding 15 a side):
		// a sheet that hugs its title measured it a fraction too narrow, and an empty second line stood under it.
		Follow(this, EventArgs.Empty);
	}

	/// <summary>The width again when the window is resized or turned while the question stands.</summary>
	private void Follow(object? sender, EventArgs e)
	{
		if (_host.Width > 0) Widen(Math.Min(_host.Width - 90, 360));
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
		// A grid, not a FlexLayout: that one takes the margins off the width twice, and the last chip of a full line came out too narrow.
		Grid chips = new() { ColumnSpacing = 8, RowSpacing = 8, Padding = 12 };
		// Three to a line; two where the phone's own large font comes on top of the app's (a sheet is about 290 dp wide).
		int columns = SystemAccessibility.TextScale * Theme.TextFactor > 1.5 ? 2 : 3;

		for (int i = 0; i < columns; i++) chips.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));

		for (int i = 0; i < values.Length; i++)
		{
			string value = values[i];

			if (i % columns == 0) chips.RowDefinitions.Add(new RowDefinition(GridLength.Auto));

			ChipButton chip = new() { Text = value, Command = new Command(() => sheet.Close(value)) };
			Dense.SetPadding(chip, new Thickness(4, 6));
			chips.Add(chip, i % columns, i / columns);
		}

		sheet.Rows.Add(chips);

		return sheet.ShowAsync();
	}

	private async Task<string?> ShowAsync()
	{
		_host.SizeChanged += Follow;

		try
		{
			IPopupResult<string?> result = await _host.ShowPopupAsync<string?>(this, Options(), CancellationToken.None);

			return result.WasDismissedByTappingOutsideOfPopup ? null : result.Result;
		}
		finally
		{
			_host.SizeChanged -= Follow;
		}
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
