using System.Globalization;
using System.Text;
using DDjourneys.Core.Models;
using DDjourneys.Localization;
using SkiaSharp;

namespace DDjourneys.Support.Sharing;

/// <summary>
/// Draws a shared journey as a PNG with the app's font and colours: route and key figures, then the timeline on a card.
/// The same code runs twice: once without a canvas to measure the height, once to draw.
/// </summary>
/// <remarks>Text stands on a baseline taken from the font's metrics: fitted into a box, a line a pixel too tall is dropped.</remarks>
public static class JourneyShareImage
{
	private const int Width = 1080;
	private const float Margin = 36;
	private const float CardInset = 34;

	// Type scale: the content (times, stops, lines) is large; the surroundings are small and quiet.
	private const float SzTitle = 38;
	private const float SzBody = 36;
	private const float SzSub = 28;
	private const float SzSmall = 25;
	private const float SzLive = 27;
	private const float SzPill = 30;
	// The picture is about 2.7 times a 400 dp phone width; corner radii follow the app's (6 dp cards).
	private const float Scale = 2.7f;
	private const float CardRadius = 6 * Scale;
	private const float RailGap = 28;
	private const float RailWidth = 8;
	private const float LineFactor = 1.32f;

	/// <summary>Renders the journey and writes it to a PNG in the cache directory; returns its path.</summary>
	/// <remarks>Call on the UI thread: the palette is captured here, the drawing runs in the background.</remarks>
	public static async Task<string> RenderToFileAsync(JourneyShareModel model, IUiStrings strings)
	{
		SharePalette palette = SharePalette.Capture();
		ShareFonts fonts = await ShareFonts.LoadAsync(Theme.Font);

		string path = FileSharing.NewPicture("journey");

		await Task.Run(
			() =>
			{
				using FileStream stream = File.Create(path);

				Render(model, strings, palette, fonts, stream);
			});

		return path;
	}

	private static void Render(JourneyShareModel model, IUiStrings strings, SharePalette palette, ShareFonts fonts, Stream output)
	{
		Geometry geometry = new Painter(null, palette, fonts).Paint(model, strings, null);

		var info = new SKImageInfo(Width, (int)Math.Ceiling(geometry.Height), SKColorType.Rgba8888, SKAlphaType.Premul);

		// Null when the picture cannot be allocated (a very long journey, low memory): said, not dereferenced.
		using SKSurface surface =
			SKSurface.Create(info)
			?? throw new InvalidOperationException("The share picture could not be created.");

		new Painter(surface.Canvas, palette, fonts).Paint(model, strings, geometry);

		using SKImage image = surface.Snapshot();
		using SKData data = image.Encode(SKEncodedImageFormat.Png, 100);

		data.SaveTo(output);
	}

	/// <summary>Result of the measuring pass: total height and the card's vertical extent.</summary>
	private sealed record Geometry(float Height, float CardTop, float CardBottom);

	/// <summary>The colours of the picture, taken from the palette in effect when sharing.</summary>
	private sealed record SharePalette(SKColor Page, SKColor Card, SKColor Ink, SKColor Muted, SKColor Accent,
		SKColor OnTime, SKColor Delay, SKColor Cancelled,
		IReadOnlyDictionary<TransitMode, SKColor> Modes,
		IReadOnlyDictionary<TransitMode, CornerRadius> Shapes)
	{
		public static SharePalette Capture()
		{
			Dictionary<TransitMode, SKColor> modes = [];
			Dictionary<TransitMode, CornerRadius> shapes = [];

			foreach (TransitMode mode in Enum.GetValues<TransitMode>())
			{
				modes[mode] = Sk(ModeColors.For(mode));
				shapes[mode] = ModeChips.For(mode).Corners;
			}

			return new SharePalette(Sk(Theme.ColorOf("Bg", Color.FromArgb("#F2F4F5"))),
				Sk(Theme.ColorOf("Surface", Colors.White)),
				Sk(Theme.ColorOf("Ink", Color.FromArgb("#0F1A1F"))),
				Sk(Theme.ColorOf("InkMuted", Color.FromArgb("#4A5960"))),
				Sk(Theme.ColorOf("Accent", Color.FromArgb("#0B6E8A"))),
				Sk(Theme.ColorOf("OnTime", Color.FromArgb("#15803D"))),
				Sk(Theme.ColorOf("Delay", Color.FromArgb("#9A5B00"))),
				Sk(Theme.ColorOf("Cancelled", Color.FromArgb("#B91C1C"))), modes, shapes);
		}

		private static SKColor Sk(Color c) => new((byte)Math.Round(c.Red * 255),
			(byte)Math.Round(c.Green * 255), (byte)Math.Round(c.Blue * 255), (byte)Math.Round(c.Alpha * 255));
	}

	/// <summary>One layout pass. Without a canvas it only measures.</summary>
	private sealed class Painter(SKCanvas? canvas, SharePalette p, ShareFonts fonts)
	{
		public Geometry Paint(JourneyShareModel model, IUiStrings strings, Geometry? known)
		{
			JourneyStrings text = strings.Journey;
			float inner = Width - (2 * Margin);
			float y = Margin;

			if (canvas is not null && known is not null)
			{
				canvas.Clear(p.Page);

				using var card = new SKPaint { Color = p.Card, IsAntialias = true };
				canvas.DrawRoundRect(new SKRect(Margin, known.CardTop, Width - Margin, known.CardBottom), CardRadius, CardRadius, card);
			}

			y += Text($"{model.Origin} → {model.Destination}", Margin, y, inner, SzTitle, fonts.Semibold, p.Ink, 2) + 6;

			List<string> figures = [with(capacity: 4)];

			if (model.Day.Length > 0)
			{
				figures.Add(model.Day);
			}

			figures.Add($"{Format.TimeOrDash(model.Departure)}–{Format.TimeOrDash(model.Arrival)}");
			figures.Add(model.DurationText);
			figures.Add(model.TransfersText);

			if (model.PriceText is { Length: > 0 } price)
			{
				figures.Add(price);
			}

			y += Text(string.Join(" · ", figures.Where(figure => figure.Length > 0)), Margin, y, inner, SzSub, fonts.Regular, p.Muted, 2);

			if (model.IsCancelled)
			{
				y += 12;
				float width = Pill(text.NotPossible, Margin, y, SzSmall, p.Cancelled, SKColors.White, fonts.Semibold);
				float height = PillHeight(SzSmall);

				if (model.BlockReason.Length > 0)
				{
					float dx = width + 14;
					Text(model.BlockReason, Margin + dx, y + ((height - LineHeight(SzSub)) / 2), inner - dx, SzSub, fonts.Semibold, p.Cancelled, 2);
				}

				y += height;
			}

			y += 24;

			float cardTop = y;

			y += CardInset;

			float left = Margin + CardInset;
			float timeColumn = TimeColumn(model);
			float rail = left + timeColumn + RailGap;
			float content = rail + RailGap;
			float contentWidth = Width - Margin - CardInset - content;

			_leftAt = null;

			for (int i = 0; i < model.Steps.Count; i++)
			{
				ShareStep step = model.Steps[i];

				y = step.Kind switch
				{
					ShareStepKind.Depart => Endpoint(step, text.Depart, left, timeColumn, rail, content, contentWidth, y),
					ShareStepKind.Ride => Ride(step, text, left, timeColumn, rail, content, contentWidth, y),
					ShareStepKind.Walk => Walk(step, text, rail, content, contentWidth, y),
					ShareStepKind.Change => Change(step, text, content, contentWidth, y),
					ShareStepKind.Stay => Stay(step, text, rail, content, contentWidth, y, walksOn: i + 1 < model.Steps.Count && model.Steps[i + 1].Kind == ShareStepKind.Walk),
					_ => Endpoint(step, text.Arrive, left, timeColumn, rail, content, contentWidth, y)
				};
			}

			y += CardInset - 6;

			float cardBottom = y;

			y += 14;
			y += Text("DDjourneys", Margin, y, inner, 20, fonts.Regular, p.Muted.WithAlpha(150), 1, alignRight: true);
			y += 22;

			return new Geometry(y, cardTop, cardBottom);
		}

		// ----- Blocks -----

		/// <summary>Where the last ride ended, while nothing but a change or a stay came after it.</summary>
		private float? _leftAt;

		/// <summary>A stop name in the content colour, its platform small underneath; returns the height.</summary>
		private float StopBlock(string name, string? platform, float x, float y, float width)
		{
			float height = Text(name, x, y, width, SzBody, fonts.Semibold, p.Ink, 2);

			if (!string.IsNullOrWhiteSpace(platform))
			{
				height += Text(platform, x, y + height, width, SzSmall, fonts.Regular, p.Muted, 1);
			}

			return height;
		}

		private float Ride(ShareStep step, JourneyStrings text, float left, float timeColumn, float rail,
			float content, float contentWidth, float y)
		{
			SKColor line = step.IsCancelled ? p.Cancelled : p.Modes.GetValueOrDefault(step.Mode, p.Accent);
			float top = y;

			// Boarding: time, node and stop on one line.
			float boardHeight = StopBlock(step.From, step.FromPlatform, content, y, contentWidth);

			TimeCell(step.Time, step.LiveTime, left, timeColumn, y);

			y += Math.Max(boardHeight, TimeCellHeight(step.LiveTime is not null && step.Time is not null)) + 12;

			// The ride itself: line pill, direction, then stops and duration.
			float pillHeight = PillHeight(SzPill);
			float pillWidth = Pill(step.Line, content, y, SzPill, line, SKColors.White, fonts.Semibold, p.Shapes.GetValueOrDefault(step.Mode));
			float rowHeight = pillHeight;

			if (step.Direction is { Length: > 0 } toward)
			{
				float dx = pillWidth + 14;
				float inset = (pillHeight - LineHeight(SzSub)) / 2;
				float h = Text($"→ {toward}", content + dx, y + inset, contentWidth - dx, SzSub, fonts.Regular, p.Ink, 2);

				rowHeight = Math.Max(rowHeight, h + inset);
			}

			y += rowHeight;

			if (step.IsCancelled)
			{
				y += 4 + Text(text.Cancelled, content, y + 4, contentWidth, SzSmall, fonts.Semibold, p.Cancelled, 1);
			}

			string stops =
				step.IntermediateStops switch
				{
					0 => string.Empty,
					1 => text.OneStop,
					int count => Format.Count(text.MultipleStops, count)
				};

			string ride = Format.Duration(step.LiveTime ?? step.Time, step.EndLiveTime ?? step.EndTime);
			string summary = stops.Length > 0 && ride.Length > 0 ? $"{stops} · {ride}" : stops + ride;

			if (summary.Length > 0)
			{
				y += 6;
				y += Text(summary, content, y, contentWidth, SzSmall, fonts.Regular, p.Muted, 1);
			}

			y += 14;

			// Alighting: time, node and stop on one line.
			float arrival = y;
			float arrivalHeight = StopBlock(step.To, step.ToPlatform, content, y, contentWidth);

			TimeCell(step.EndTime, step.EndLiveTime, left, timeColumn, y);

			if (canvas is not null)
			{
				float from = top + (LineHeight(SzBody) / 2);
				float to = arrival + (LineHeight(SzBody) / 2);

				using var paint = new SKPaint { Color = line, IsAntialias = true };

				// A change within a stop is no walk: the rail comes down from the ride before, in this ride's colour.
				if (_leftAt is { } end)
				{
					canvas.DrawRect(new SKRect(rail - (RailWidth / 2), end + 13, rail + (RailWidth / 2), from), paint);
				}

				_leftAt = to;

				canvas.DrawRoundRect(new SKRect(rail - (RailWidth / 2), from, rail + (RailWidth / 2), to), RailWidth / 2, RailWidth / 2, paint);

				if (step.StartsJourney)
				{
					EndRing(rail, from);
				}
				else
				{
					Node(rail, from, line);
				}

				if (step.EndsJourney)
				{
					EndRing(rail, to);
				}
				else
				{
					Node(rail, to, line);
				}
			}

			return y + Math.Max(arrivalHeight, TimeCellHeight(step.EndLiveTime is not null && step.EndTime is not null)) + 26;
		}

		private float Walk(ShareStep step, JourneyStrings text, float rail, float content, float contentWidth, float y)
		{
			string duration = step.Duration is { } walk && walk > TimeSpan.Zero ? Format.Duration(walk) : string.Empty;
			string label = string.Join(' ', new[] { text.Walk, duration, text.To, step.To }.Where(part => part.Length > 0));

			if (step.WaitTime is { } left && left >= TimeSpan.FromMinutes(1))
			{
				label += $" · {Format.Wait(left, step.IsSpare, text)}";
			}

			SKColor color = step.IsEndangered ? p.Cancelled : p.Muted;
			float height = Text(label, content, y + 4, contentWidth, SzSub, fonts.Regular, color, 3) + 8;

			height = Math.Max(44, height + Risk(step, text, content, y + height, contentWidth));

			if (canvas is not null)
			{
				// Dotted rail: walking is not a vehicle.
				Dots(rail, y, height);
				_leftAt = null;
			}

			return y + height + 16;
		}

		private float Change(ShareStep step, JourneyStrings text, float content, float contentWidth, float y)
		{
			string wait = Format.Wait(step.Duration ?? TimeSpan.Zero, step.IsSpare, text);

			SKColor color = step.IsEndangered ? p.Cancelled : p.Muted;
			const float icon = 28;

			float height = Text($"{text.ChangeAt} {step.From} · {wait}", content + icon + 10, y + 4, contentWidth - icon - 10, SzSub, fonts.Regular, color, 2) + 8;

			if (canvas is not null)
			{
				ChangeIcon(content, y + 4 + ((LineHeight(SzSub) - icon) / 2), icon, color);
			}

			height += Risk(step, text, content + icon + 10, y + height, contentWidth - icon - 10);

			// The next ride draws the rail through the change.
			return y + Math.Max(44, height) + 16;
		}

		/// <summary>That a change may be missed or is held, under it; returns the height.</summary>
		private float Risk(ShareStep step, JourneyStrings text, float x, float y, float width) =>
			step.IsEndangered ? Text(text.ConnectionMayBeMissed, x, y, width, SzSmall, fonts.Semibold, p.Cancelled, 2)
				: step.IsGuaranteed ? Text(text.ConnectionGuaranteed, x, y, width, SzSmall, fonts.Semibold, p.OnTime, 2) : 0;

		private float Stay(ShareStep step, JourneyStrings text, float rail, float content, float contentWidth, float y, bool walksOn)
		{
			string length = step.StayText(text) is { Length: > 0 } stay ? $" · {stay}" : string.Empty;
			float height = Math.Max(44, Text($"{step.From}{length}", content, y + 4, contentWidth, SzSub, fonts.Semibold, p.Ink, 2) + 8);

			if (canvas is not null && walksOn)
			{
				Dots(rail, y, height);
			}

			return y + height + 16;
		}

		/// <summary>The starting point or the destination: a ring on the rail, the place in the content colour.</summary>
		private float Endpoint(ShareStep step, string caption, float left, float timeColumn, float rail,
			float content, float contentWidth, float y)
		{
			// The place in the content style, what it is (start, destination) small and quiet under it.
			float height = Text(step.To, content, y, contentWidth, SzBody, fonts.Semibold, p.Ink, 3);
			string label = caption.Length > 0 ? char.ToUpper(caption[0], CultureInfo.CurrentCulture) + caption[1..] : caption;
			height += Text(label, content, y + height, contentWidth, SzSmall, fonts.Regular, p.Muted, 1);

			TimeCell(step.Time, null, left, timeColumn, y);

			if (canvas is not null)
			{
				EndRing(rail, y + (LineHeight(SzBody) / 2));
			}

			return y + Math.Max(height, LineHeight(SzBody)) + 18;
		}

		/// <summary>The mark of the journey's start and destination: an accent ring (rides and walks get plain nodes).</summary>
		private void EndRing(float x, float y)
		{
			using var ring = new SKPaint { Color = p.Accent, IsAntialias = true };
			using var hole = new SKPaint { Color = p.Card, IsAntialias = true };

			canvas!.DrawCircle(x, y, 15, ring);
			canvas.DrawCircle(x, y, 5.5f, hole);
		}

		/// <summary>A dotted stretch of rail: a walk from one place to another.</summary>
		private void Dots(float x, float top, float height)
		{
			using var dots = new SKPaint { Color = p.Muted.WithAlpha(150), IsAntialias = true };

			for (float dot = top + 6; dot < top + height - 2; dot += 13)
			{
				canvas!.DrawCircle(x, dot, 3.2f, dots);
			}
		}

		// ----- Primitives -----

		/// <summary>The time column fits the widest time shown, so the rail sits close to the times.</summary>
		private float TimeColumn(JourneyShareModel model)
		{
			float widest = Measure("00:00", fonts.Semibold, SzBody);

			foreach (ShareStep step in model.Steps)
			{
				foreach (DateTimeOffset? time in new[] { step.Time, step.EndTime })
				{
					widest = Math.Max(widest, Measure(Format.TimeOrDash(time), fonts.Semibold, SzBody));
				}

				foreach (DateTimeOffset? time in new[] { step.LiveTime, step.EndLiveTime })
				{
					if (time is not null)
					{
						widest = Math.Max(widest, Measure(Format.TimeOrDash(time), fonts.Semibold, SzLive));
					}
				}
			}

			return widest + 4;
		}

		/// <summary>The time on the same line as its stop; a real-time deviation sits right under it.</summary>
		private void TimeCell(DateTimeOffset? planned, DateTimeOffset? live, float left, float width, float y)
		{
			Text(Format.TimeOrDash(planned), left, y, width, SzBody, fonts.Semibold, p.Ink, 1, alignRight: true);

			if (live is { } actual && planned is { } plan)
			{
				SKColor color = actual > plan ? p.Delay : p.OnTime;

				Text(Format.TimeOrDash(actual), left, y + LineHeight(SzBody), width, SzLive, fonts.Semibold, color, 1, alignRight: true);
			}
		}

		private static float TimeCellHeight(bool withLive) =>
			LineHeight(SzBody) + (withLive ? LineHeight(SzLive) : 0);

		private void Node(float x, float y, SKColor color)
		{
			using var fill = new SKPaint { Color = p.Card, IsAntialias = true };
			using var ring = new SKPaint { Color = color, IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 5 };

			canvas!.DrawCircle(x, y, 12, fill);
			canvas.DrawCircle(x, y, 10.5f, ring);
		}

		private void ChangeIcon(float x, float y, float size, SKColor color)
		{
			using var paint =
				new SKPaint
				{
					Color = color,
					IsAntialias = true,
					Style = SKPaintStyle.Stroke,
					StrokeWidth = size * 0.11f,
					StrokeCap = SKStrokeCap.Round
				};

			float s = size;

			// Upper arrow to the right, lower arrow to the left; the round caps join the segments.
			canvas!.DrawLine(x + (s * 0.12f), y + (s * 0.32f), x + (s * 0.86f), y + (s * 0.32f), paint);
			canvas!.DrawLine(x + (s * 0.66f), y + (s * 0.12f), x + (s * 0.88f), y + (s * 0.32f), paint);
			canvas!.DrawLine(x + (s * 0.88f), y + (s * 0.32f), x + (s * 0.66f), y + (s * 0.52f), paint);

			canvas!.DrawLine(x + (s * 0.88f), y + (s * 0.70f), x + (s * 0.14f), y + (s * 0.70f), paint);
			canvas!.DrawLine(x + (s * 0.34f), y + (s * 0.50f), x + (s * 0.12f), y + (s * 0.70f), paint);
			canvas!.DrawLine(x + (s * 0.12f), y + (s * 0.70f), x + (s * 0.34f), y + (s * 0.90f), paint);
		}

		/// <summary>
		/// A label on a filled shape; returns its width. Without <paramref name="corners"/> it is a full pill,
		/// otherwise it takes the mode's shape from the app (pill, rounded square, leaf, ...).
		/// </summary>
		private float Pill(string label, float x, float y, float size, SKColor fill, SKColor ink, SKTypeface face, CornerRadius? corners = null)
		{
			float padding = size * 0.65f;
			float height = PillHeight(size);
			float labelWidth = Measure(label, face, size);
			float width = Math.Max(height, labelWidth + (2 * padding));

			if (canvas is not null)
			{
				using var paint = new SKPaint { Color = fill, IsAntialias = true };

				var rect = new SKRect(x, y, x + width, y + height);
				float half = height / 2;

				if (corners is { } c)
				{
					float R(double value) => Math.Min(half, (float)value * Scale);

					using var shape = new SKRoundRect();
					shape.SetRectRadii(
						rect,
						[
							new SKPoint(R(c.TopLeft), R(c.TopLeft)),
							new SKPoint(R(c.TopRight), R(c.TopRight)),
							new SKPoint(R(c.BottomRight), R(c.BottomRight)),
							new SKPoint(R(c.BottomLeft), R(c.BottomLeft))]);
					canvas.DrawRoundRect(shape, paint);
				}
				else
				{
					canvas.DrawRoundRect(rect, half, half, paint);
				}

				DrawLine(label, x + ((width - labelWidth) / 2), y + ((height - LineHeight(size)) / 2), size, face, ink);
			}

			return width;
		}

		private static float PillHeight(float size) => size * 1.75f;

		private static float LineHeight(float size) => size * LineFactor;

		/// <summary>Wrapped text with at most <paramref name="maxLines"/> lines; returns its height.</summary>
		private float Text(string value, float x, float y, float width, float size, SKTypeface face,
			SKColor color, int maxLines, bool alignRight = false)
		{
			List<string> lines = Wrap(value, face, size, width, maxLines);

			if (canvas is not null)
			{
				for (int i = 0; i < lines.Count; i++)
				{
					float start = alignRight ? x + width - Measure(lines[i], face, size) : x;

					DrawLine(lines[i], start, y + (i * LineHeight(size)), size, face, color);
				}
			}

			return lines.Count * LineHeight(size);
		}

		/// <summary>One line at an explicit baseline, split into runs of faces that have the glyphs.</summary>
		private void DrawLine(string line, float x, float top, float size, SKTypeface face, SKColor color)
		{
			using var probe = new SKFont(face, size);
			SKFontMetrics metrics = probe.Metrics;

			// Centre the font's own ascent+descent inside the line box.
			float glyphHeight = metrics.Descent - metrics.Ascent;
			float baseline = top + ((LineHeight(size) - glyphHeight) / 2) - metrics.Ascent;

			using var paint = new SKPaint { Color = color, IsAntialias = true };

			foreach ((string run, SKTypeface runFace) in Runs(line, face))
			{
				using var font = new SKFont(runFace, size) { Subpixel = true };

				canvas!.DrawText(run, x, baseline, SKTextAlign.Left, font, paint);
				x += font.MeasureText(run);
			}
		}

		private float Measure(string value, SKTypeface face, float size)
		{
			float width = 0;

			foreach ((string run, SKTypeface runFace) in Runs(value, face))
			{
				using var font = new SKFont(runFace, size);
				width += font.MeasureText(run);
			}

			return width;
		}

		private IEnumerable<(string Run, SKTypeface Face)> Runs(string value, SKTypeface preferred)
		{
			var builder = new StringBuilder();
			SKTypeface? current = null;

			foreach (Rune rune in value.EnumerateRunes())
			{
				SKTypeface face = fonts.For(preferred, rune.Value);

				if (current is not null && !ReferenceEquals(face, current))
				{
					yield return (builder.ToString(), current);
					builder.Clear();
				}

				current = face;
				builder.Append(rune);
			}

			if (current is not null && builder.Length > 0)
			{
				yield return (builder.ToString(), current);
			}
		}

		/// <summary>Greedy word wrap with an ellipsis on the last line when the text is longer.</summary>
		private List<string> Wrap(string value, SKTypeface face, float size, float width, int maxLines)
		{
			List<string> lines = [];
			string[] words = value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
			string current = string.Empty;

			for (int i = 0; i < words.Length; i++)
			{
				string candidate = current.Length == 0 ? words[i] : $"{current} {words[i]}";

				if (current.Length > 0 && Measure(candidate, face, size) > width)
				{
					lines.Add(current);
					current = words[i];

					if (lines.Count == maxLines)
					{
						// No room left: shorten the last line and mark the cut.
						lines[^1] = Ellipsize($"{lines[^1]} {string.Join(' ', words.Skip(i))}", face, size, width);
						return lines;
					}
				}
				else
				{
					current = candidate;
				}
			}

			if (current.Length > 0)
			{
				lines.Add(Measure(current, face, size) > width ? Ellipsize(current, face, size, width) : current);
			}

			return lines.Count == 0 ? [string.Empty] : lines;
		}

		private string Ellipsize(string value, SKTypeface face, float size, float width)
		{
			string text = value;

			while (text.Length > 1 && Measure($"{text}…", face, size) > width)
			{
				text = text[..^1];
			}

			return $"{text.TrimEnd()}…";
		}
	}
}