using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace DDjourneys.Core.Providers.Vvo.Parsing;

/// <summary>
/// VVO notices (plain text, HTML fragments, Markdown or a mixture) as plain text; paragraphs, lists, line breaks and
/// links are kept.
/// </summary>
public static partial class VvoNoticeParser
{
	private sealed record AnchorContext(string? Href)
	{
		public StringBuilder Text { get; } = new();
	}

	/// <summary>One tag; the name in lower case.</summary>
	private readonly record struct HtmlTag(string Name, bool IsClosing, bool IsSelfClosing, string Attributes);

	[GeneratedRegex(@"<\s*/?\s*(?:a|abbr|address|article|aside|b|big|blockquote|body|br|caption|center|code|col|del|details|div|em|figcaption|figure|font|footer|h[1-6]|head|header|hr|i|img|ins|li|main|mark|nav|ol|p|pre|q|rp|rt|s|script|section|small|span|strike|strong|style|sub|summary|sup|table|tbody|td|tfoot|th|thead|tr|u|ul|wbr)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
	private static partial Regex KnownHtmlTagRegex();

	[GeneratedRegex(@"&(?:#\d+|#x[0-9a-f]+|[a-z][a-z0-9]+);", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
	private static partial Regex HtmlEntityRegex();

	[GeneratedRegex(@"(?m)^\s{0,3}(?:#{1,6}\s|[-*+]\s|\d+[.)]\s|>\s)", RegexOptions.CultureInvariant)]
	private static partial Regex MarkdownBlockRegex();

	[GeneratedRegex(@"(?:\[[^\]\r\n]+\]\(\s*(?:<[^>\r\n]+>|[^)\r\n]+)\s*\)|\*\*[^*\r\n]+\*\*|__[^_\r\n]+__|`[^`\r\n]+`)", RegexOptions.CultureInvariant)]
	private static partial Regex MarkdownInlineRegex();

	[GeneratedRegex(@"(?<image>!?)[\[](?<text>[^\]\r\n]+)[\]]\(\s*(?:<(?<angle>[^>\r\n]+)>|(?<url>[^)\r\n]+))\s*\)", RegexOptions.CultureInvariant)]
	private static partial Regex MarkdownLinkRegex();

	[GeneratedRegex(@"<(?<url>(?:https?://|mailto:|tel:)[^>\r\n]+)>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
	private static partial Regex MarkdownAutolinkRegex();

	[GeneratedRegex(@"(?<name>[A-Za-z_:][A-Za-z0-9_.:-]*)(?:\s*=\s*(?:""(?<double>[^""]*)""|'(?<single>[^']*)'|(?<bare>[^\s""'=<>`]+)))?", RegexOptions.CultureInvariant)]
	private static partial Regex HtmlAttributeRegex();

	public static IReadOnlyList<string> Parse(IEnumerable<string>? notices)
	{
		return [.. (notices ?? []).Select(Parse).Where(static value => value.Length > 0)];
	}

	public static string Parse(string? notice)
	{
		if (string.IsNullOrWhiteSpace(notice)) return string.Empty;

		string text = notice.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');

		bool html = KnownHtmlTagRegex().IsMatch(text) || HtmlEntityRegex().IsMatch(text);

		bool markdown =
			MarkdownBlockRegex().IsMatch(text)
			|| MarkdownInlineRegex().IsMatch(text)
			|| MarkdownAutolinkRegex().IsMatch(text);

		// HTML first: its tags must not break Markdown links apart.
		if (html) text = ParseHtml(text);

		if (markdown) text = ParseMarkdown(text);

		return NormalizeOutput(text);
	}

	private static string ParseMarkdown(string text)
	{
		string result =
			MarkdownLinkRegex().Replace(
				text,
				static match =>
				{
					string label = match.Groups["text"].Value;

					string url =
						match.Groups["angle"].Success
							? match.Groups["angle"].Value
							: match.Groups["url"].Value;

					bool image = match.Groups["image"].Value == "!";

					return image ? CleanInlineText(label) : FormatLink(label, url);
				});

		result = MarkdownAutolinkRegex().Replace(result, static match => match.Groups["url"].Value);

		return WebUtility.HtmlDecode(result);
	}

	private static string ParseHtml(string text)
	{
		var output = new StringBuilder(text.Length);

		var anchors = new Stack<AnchorContext>();

		for (int index = 0; index < text.Length;)
		{
			if (text[index] != '<')
			{
				int next = text.IndexOf('<', index);

				if (next < 0)
				{
					next = text.Length;
				}

				AppendText(output, anchors, text[index..next]);

				index = next;
				continue;
			}

			if (text.AsSpan(index).StartsWith("<!--", StringComparison.Ordinal))
			{
				int close = text.IndexOf("-->", index + 4, StringComparison.Ordinal);

				index = close < 0 ? text.Length : close + 3;

				continue;
			}

			if (TagEnd(text, index) is not { } end)
			{
				// A '<' that does not form a complete tag is ordinary text; reading goes on behind it.
				AppendText(output, anchors, "<");

				index++;
				continue;
			}

			string inner = text[(index + 1)..(end - 1)].Trim();

			index = end;

			// An autolink: <https://...>
			if (IsUrl(inner))
			{
				AppendText(output, anchors, inner);

				continue;
			}

			if (ParseTag(inner) is not { } tag) continue;

			if (!tag.IsClosing && tag.Name is "script" or "style")
			{
				index = SkipElement(text, end, tag.Name);

				continue;
			}

			ProcessTag(output, anchors, tag);
		}

		// A missing </a> must not lose the text behind it.
		while (anchors.Count > 0)
		{
			AnchorContext anchor = anchors.Pop();

			AppendLink(output, anchors, anchor.Text.ToString(), anchor.Href);
		}

		return output.ToString();
	}

	private static void ProcessTag(StringBuilder output, Stack<AnchorContext> anchors, HtmlTag tag)
	{
		switch (tag.Name)
		{
			case "a" when tag.IsClosing:
				if (anchors.TryPop(out AnchorContext? anchor)) AppendLink(output, anchors, anchor.Text.ToString(), anchor.Href);

				break;

			case "a" when tag.IsSelfClosing:
				AppendLink(output, anchors, string.Empty, GetAttribute(tag.Attributes, "href"));

				break;

			case "a":
				anchors.Push(new AnchorContext(GetAttribute(tag.Attributes, "href")));

				break;

			case "img" when !tag.IsClosing:
				AppendText(output, anchors,
					GetAttribute(tag.Attributes, "alt") is { } alt && !string.IsNullOrWhiteSpace(alt)
						? alt
						: GetAttribute(tag.Attributes, "src") ?? string.Empty);

				break;

			case "wbr":
				AppendText(output, anchors, " ");

				break;

			case "hr":
				AppendNewLine(output, anchors);
				AppendText(output, anchors, "—");
				AppendNewLine(output, anchors);

				break;

			case "li" when !tag.IsClosing:
				AppendNewLine(output, anchors);
				AppendText(output, anchors, "• ");

				break;

			case "td" or "th":
				StringBuilder target = CurrentTarget(output, anchors);

				if (!tag.IsClosing && target.Length > 0 && !char.IsWhiteSpace(target[^1])) target.Append(" · ");

				break;

			case "br" or "tr" or "li"
				or "p" or "div" or "section" or "article" or "header" or "footer" or "main" or "nav" or "aside"
				or "address" or "blockquote" or "pre" or "figure" or "figcaption" or "details" or "summary"
				or "ul" or "ol" or "dt" or "dd" or "table" or "caption" or "thead" or "tbody" or "tfoot"
				or "h1" or "h2" or "h3" or "h4" or "h5" or "h6":
				AppendNewLine(output, anchors);

				break;
		}
	}

	private static void AppendText(StringBuilder output, Stack<AnchorContext> anchors, string value) =>
		CurrentTarget(output, anchors).Append(WebUtility.HtmlDecode(value));

	private static void AppendNewLine(StringBuilder output, Stack<AnchorContext> anchors)
	{
		StringBuilder target = CurrentTarget(output, anchors);

		if (target.Length == 0 || target[^1] == '\n') return;

		target.Append('\n');
	}

	private static void AppendLink(StringBuilder output, Stack<AnchorContext> anchors, string label, string? href) =>
		CurrentTarget(output, anchors).Append(FormatLink(label, href));

	private static StringBuilder CurrentTarget(StringBuilder output, Stack<AnchorContext> anchors) =>
		anchors.TryPeek(out AnchorContext? anchor) ? anchor.Text : output;

	private static string FormatLink(string? label, string? href)
	{
		string cleanLabel = CleanInlineText(label);

		string cleanHref = CleanInlineText(href);

		if (cleanLabel.Length == 0) return cleanHref;

		if (cleanHref.Length == 0) return cleanLabel;

		if (string.Equals(NormalizeUrlForComparison(cleanLabel), NormalizeUrlForComparison(cleanHref),
			StringComparison.OrdinalIgnoreCase))
		{
			return cleanLabel;
		}

		return $"{cleanLabel} ({cleanHref})";
	}

	private static string CleanInlineText(string? value)
	{
		if (string.IsNullOrWhiteSpace(value)) return string.Empty;

		string text =
			WebUtility.HtmlDecode(value).Replace('\u00A0', ' ').Replace('\uFEFF', ' ').Replace('\r', ' ')
				.Replace('\n', ' ').Replace('\t', ' ');

		while (text.Contains("  ", StringComparison.Ordinal))
		{
			text = text.Replace("  ", " ", StringComparison.Ordinal);
		}

		return text.Trim();
	}

	private static string NormalizeUrlForComparison(string value)
	{
		if (!Uri.TryCreate(value, UriKind.Absolute, out Uri? uri)) return value.TrimEnd('/');

		return uri.GetComponents(
				UriComponents.SchemeAndServer
				| UriComponents.PathAndQuery,
				UriFormat.UriEscaped).TrimEnd('/');
	}

	private static string? GetAttribute(string attributes, string wantedName)
	{
		foreach (Match match in
			HtmlAttributeRegex().Matches(attributes))
		{
			string name = match.Groups["name"].Value;

			if (!name.Equals(wantedName, StringComparison.OrdinalIgnoreCase)) continue;

			if (match.Groups["double"].Success) return match.Groups["double"].Value;

			if (match.Groups["single"].Success) return match.Groups["single"].Value;

			return match.Groups["bare"].Value;
		}

		return null;
	}

	/// <summary>The tag between the angle brackets; null for a declaration or anything without a name.</summary>
	private static HtmlTag? ParseTag(string inner)
	{
		bool closing = inner.StartsWith('/');

		if (closing) inner = inner[1..].TrimStart();

		bool selfClosing = inner.EndsWith('/');

		if (selfClosing) inner = inner[..^1].TrimEnd();

		int length = 0;

		while (length < inner.Length && (char.IsLetterOrDigit(inner[length]) || inner[length] is ':' or '_' or '-'))
		{
			length++;
		}

		return length == 0 ? null : new HtmlTag(inner[..length].ToLowerInvariant(), closing, selfClosing, inner[length..]);
	}

	/// <summary>The position behind the tag that starts at <paramref name="start"/>; null when none does.</summary>
	private static int? TagEnd(string text, int start)
	{
		// A tag starts with a name, a slash or a declaration: "Wartezeit < 10 min" is a comparison, and
		// reading it as a tag would swallow the text up to the next '>'.
		if (start + 1 >= text.Length || !(char.IsAsciiLetter(text[start + 1]) || text[start + 1] is '/' or '!' or '?'))
		{
			return null;
		}

		char quote = '\0';

		for (int index = start + 1; index < text.Length; index++)
		{
			char c = text[index];

			if (quote != '\0')
			{
				if (c == quote) quote = '\0';
			}
			else if (c is '\'' or '"')
			{
				quote = c;
			}
			else if (c == '>')
			{
				return index + 1;
			}
		}

		return null;
	}

	private static bool IsUrl(string text) =>
		text.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
		|| text.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
		|| text.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase)
		|| text.StartsWith("tel:", StringComparison.OrdinalIgnoreCase);

	private static int SkipElement(string text, int start, string elementName)
	{
		string closing = $"</{elementName}";

		int index = text.IndexOf(closing, start, StringComparison.OrdinalIgnoreCase);

		if (index < 0) return text.Length;

		int end = text.IndexOf('>', index);

		return end < 0 ? text.Length : end + 1;
	}

	private static string NormalizeOutput(string value)
	{
		value =
			value.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n')
				.Replace('\u00A0', ' ').Replace('\uFEFF', ' ').Replace("\u200B", string.Empty, StringComparison.Ordinal)
				.Replace("\u200C", string.Empty, StringComparison.Ordinal)
				.Replace("\u200D", string.Empty, StringComparison.Ordinal);

		var output = new StringBuilder(value.Length);
		bool blank = false;

		foreach (string raw in value.Split('\n'))
		{
			string line = raw.Trim();

			if (line.Length == 0)
			{
				blank = output.Length > 0;

				continue;
			}

			// At most one blank line between paragraphs.
			if (output.Length > 0) output.Append(blank ? "\n\n" : "\n");

			output.Append(line);
			blank = false;
		}

		return output.ToString();
	}
}
