using System.Text;
using System.Text.RegularExpressions;

namespace com.maddentist.dentalAI.SharedUI.Helpers;

/// <summary>
/// Base type for block-level elements produced by <see cref="ReleaseNotesMarkdownParser"/>.
/// </summary>
public abstract record MarkdownBlock;

/// <summary>
/// Represents an ATX Markdown heading (<c>#</c> through <c>######</c>).
/// </summary>
/// <param name="Level">Heading level clamped to <c>1..6</c>.</param>
/// <param name="Inlines">Parsed inline spans within the heading text.</param>
public sealed record MarkdownHeadingBlock(int Level, IReadOnlyList<MarkdownInline> Inlines) : MarkdownBlock;

/// <summary>
/// Represents a paragraph of inline Markdown content.
/// </summary>
/// <param name="Inlines">Parsed inline spans within the paragraph.</param>
public sealed record MarkdownParagraphBlock(IReadOnlyList<MarkdownInline> Inlines) : MarkdownBlock;

/// <summary>
/// Represents an ordered (<c>1.</c>) or unordered (<c>-</c>, <c>*</c>, <c>+</c>) list block.
/// </summary>
/// <param name="IsOrdered"><c>true</c> for numbered lists; <c>false</c> for bullet lists.</param>
/// <param name="Items">Parsed inline spans for each list item.</param>
public sealed record MarkdownListBlock(bool IsOrdered, IReadOnlyList<IReadOnlyList<MarkdownInline>> Items) : MarkdownBlock;

/// <summary>
/// Represents a Markdown blockquote (<c>&gt;</c>).
/// </summary>
/// <param name="Inlines">Parsed inline spans within the quoted text.</param>
public sealed record MarkdownBlockquoteBlock(IReadOnlyList<MarkdownInline> Inlines) : MarkdownBlock;

/// <summary>
/// Represents a fenced code block (<c>```</c>).
/// </summary>
/// <param name="Code">Verbatim code content without surrounding fence markers.</param>
/// <param name="Language">Optional info-string language identifier.</param>
public sealed record MarkdownCodeBlock(string Code, string? Language) : MarkdownBlock;

/// <summary>
/// Represents a horizontal rule (<c>---</c>, <c>***</c>, or <c>___</c>).
/// </summary>
public sealed record MarkdownHorizontalRuleBlock() : MarkdownBlock;

/// <summary>
/// Base type for inline-level elements produced by <see cref="ReleaseNotesMarkdownParser"/>.
/// </summary>
public abstract record MarkdownInline;

/// <summary>
/// Represents plain literal text.
/// </summary>
/// <param name="Text">Unescaped literal text.</param>
public sealed record MarkdownTextInline(string Text) : MarkdownInline;

/// <summary>
/// Represents strongly emphasized text (<c>**bold**</c> or <c>__bold__</c>).
/// </summary>
/// <param name="Children">Nested inline spans inside the bold run.</param>
public sealed record MarkdownBoldInline(IReadOnlyList<MarkdownInline> Children) : MarkdownInline;

/// <summary>
/// Represents emphasized text (<c>*italic*</c> or <c>_italic_</c>).
/// </summary>
/// <param name="Children">Nested inline spans inside the italic run.</param>
public sealed record MarkdownItalicInline(IReadOnlyList<MarkdownInline> Children) : MarkdownInline;

/// <summary>
/// Represents inline code (<c>`code`</c>).
/// </summary>
/// <param name="Code">Verbatim inline code text.</param>
public sealed record MarkdownCodeInline(string Code) : MarkdownInline;

/// <summary>
/// Represents a validated HTTPS hyperlink (<c>[label](https://...)</c>).
/// </summary>
/// <param name="Label">Display text for the link.</param>
/// <param name="Url">Normalized absolute HTTPS URL.</param>
public sealed record MarkdownLinkInline(string Label, string Url) : MarkdownInline;

/// <summary>
/// Pure, zero-dependency, XSS-safe subset Markdown parser for GitHub Release notes displayed in the
/// update dialog. Outputs strongly typed AST nodes so Blazor renders standard Razor elements without
/// raw HTML injection (<c>MarkupString</c>).
/// </summary>
public static partial class ReleaseNotesMarkdownParser
{
    /// <summary>
    /// Parses a Markdown document string into an ordered sequence of block-level elements.
    /// </summary>
    /// <param name="markdown">Raw Markdown text (for example, a GitHub Release body).</param>
    /// <returns>Immutable list of parsed blocks, or an empty list when input is null or whitespace.</returns>
    public static IReadOnlyList<MarkdownBlock> Parse(string? markdown)
    {
        if (string.IsNullOrWhiteSpace(markdown))
        {
            return [];
        }

        var normalized = markdown.Replace("\r\n", "\n", StringComparison.Ordinal)
                                 .Replace('\r', '\n');
        var lines = normalized.Split('\n');
        var blocks = new List<MarkdownBlock>();

        var index = 0;
        while (index < lines.Length)
        {
            var rawLine = lines[index];
            var trimmed = rawLine.Trim();

            if (trimmed.Length == 0)
            {
                index++;
                continue;
            }

            // Fenced code block (``` or ```lang)
            if (trimmed.StartsWith("```", StringComparison.Ordinal))
            {
                var language = trimmed.Length > 3 ? trimmed[3..].Trim() : null;
                if (string.IsNullOrEmpty(language))
                {
                    language = null;
                }

                index++;
                var codeBuilder = new StringBuilder();
                while (index < lines.Length && !lines[index].TrimStart().StartsWith("```", StringComparison.Ordinal))
                {
                    if (codeBuilder.Length > 0)
                    {
                        codeBuilder.Append('\n');
                    }

                    codeBuilder.Append(lines[index]);
                    index++;
                }

                // Skip closing fence if present.
                if (index < lines.Length)
                {
                    index++;
                }

                blocks.Add(new MarkdownCodeBlock(codeBuilder.ToString(), language));
                continue;
            }

            // Horizontal rule (---, ***, ___)
            if (HorizontalRuleRegex().IsMatch(trimmed))
            {
                blocks.Add(new MarkdownHorizontalRuleBlock());
                index++;
                continue;
            }

            // ATX heading (# .. ######)
            var headingMatch = HeadingRegex().Match(trimmed);
            if (headingMatch.Success)
            {
                var level = Math.Clamp(headingMatch.Groups[1].Value.Length, 1, 6);
                var content = headingMatch.Groups[2].Value.Trim();
                blocks.Add(new MarkdownHeadingBlock(level, ParseInlines(content)));
                index++;
                continue;
            }

            // Blockquote (> ...)
            if (trimmed.StartsWith('>'))
            {
                var quoteLines = new List<string>();
                while (index < lines.Length)
                {
                    var quoteTrimmed = lines[index].Trim();
                    if (!quoteTrimmed.StartsWith('>'))
                    {
                        break;
                    }

                    var quoteContent = quoteTrimmed.Length > 1 && quoteTrimmed[1] == ' '
                        ? quoteTrimmed[2..]
                        : quoteTrimmed[1..];
                    quoteLines.Add(quoteContent);
                    index++;
                }

                blocks.Add(new MarkdownBlockquoteBlock(ParseInlines(string.Join(" ", quoteLines))));
                continue;
            }

            // Unordered list (-, *, +)
            if (UnorderedListRegex().IsMatch(trimmed))
            {
                var items = new List<IReadOnlyList<MarkdownInline>>();
                while (index < lines.Length)
                {
                    var itemMatch = UnorderedListRegex().Match(lines[index].Trim());
                    if (!itemMatch.Success)
                    {
                        break;
                    }

                    items.Add(ParseInlines(itemMatch.Groups[1].Value.Trim()));
                    index++;
                }

                blocks.Add(new MarkdownListBlock(IsOrdered: false, items));
                continue;
            }

            // Ordered list (1., 2., ...)
            if (OrderedListRegex().IsMatch(trimmed))
            {
                var items = new List<IReadOnlyList<MarkdownInline>>();
                while (index < lines.Length)
                {
                    var itemMatch = OrderedListRegex().Match(lines[index].Trim());
                    if (!itemMatch.Success)
                    {
                        break;
                    }

                    items.Add(ParseInlines(itemMatch.Groups[1].Value.Trim()));
                    index++;
                }

                blocks.Add(new MarkdownListBlock(IsOrdered: true, items));
                continue;
            }

            // Paragraph: gather consecutive plain lines until a blank line or block starter.
            var paragraphLines = new List<string>();
            while (index < lines.Length)
            {
                var candidate = lines[index].Trim();
                if (candidate.Length == 0 || StartsNewBlock(candidate))
                {
                    break;
                }

                paragraphLines.Add(candidate);
                index++;
            }

            if (paragraphLines.Count > 0)
            {
                blocks.Add(new MarkdownParagraphBlock(ParseInlines(string.Join(" ", paragraphLines))));
            }
        }

        return blocks;
    }

    /// <summary>
    /// Parses inline Markdown syntax (code, links, bold, italic) within a single block string.
    /// </summary>
    /// <param name="text">Single-line or joined block text to tokenize.</param>
    /// <returns>Immutable sequence of inline AST nodes.</returns>
    public static IReadOnlyList<MarkdownInline> ParseInlines(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return [];
        }

        var result = new List<MarkdownInline>();
        var plainBuffer = new StringBuilder();
        var i = 0;

        void FlushPlain()
        {
            if (plainBuffer.Length > 0)
            {
                result.Add(new MarkdownTextInline(plainBuffer.ToString()));
                plainBuffer.Clear();
            }
        }

        while (i < text.Length)
        {
            // Backslash escape for common Markdown punctuation.
            if (text[i] == '\\' && i + 1 < text.Length)
            {
                plainBuffer.Append(text[i + 1]);
                i += 2;
                continue;
            }

            // Inline code span: `...`
            if (text[i] == '`')
            {
                var end = text.IndexOf('`', i + 1);
                if (end > i + 1)
                {
                    FlushPlain();
                    result.Add(new MarkdownCodeInline(text[(i + 1)..end]));
                    i = end + 1;
                    continue;
                }
            }

            // Hyperlink: [label](url) — strictly allow https:// URLs only.
            if (text[i] == '[')
            {
                var closeBracket = text.IndexOf(']', i + 1);
                if (closeBracket > i + 1 && closeBracket + 1 < text.Length && text[closeBracket + 1] == '(')
                {
                    var closeParen = FindClosingParen(text, closeBracket + 2);
                    if (closeParen > closeBracket + 2)
                    {
                        var label = text[(i + 1)..closeBracket];
                        var rawUrl = text[(closeBracket + 2)..closeParen].Trim();
                        FlushPlain();

                        if (TryNormalizeHttpsUrl(rawUrl, out var safeUrl))
                        {
                            result.Add(new MarkdownLinkInline(label, safeUrl));
                        }
                        else
                        {
                            result.Add(new MarkdownTextInline(label));
                        }

                        i = closeParen + 1;
                        continue;
                    }
                }
            }

            // Bold: **...** or __...__
            if (i + 1 < text.Length && ((text[i] == '*' && text[i + 1] == '*') || (text[i] == '_' && text[i + 1] == '_')))
            {
                var marker = text.Substring(i, 2);
                var end = FindClosingBoldMarker(text, i + 2, marker);
                if (end > i + 2)
                {
                    FlushPlain();
                    result.Add(new MarkdownBoldInline(ParseInlines(text[(i + 2)..end])));
                    i = end + 2;
                    continue;
                }
            }

            // Italic: *...* or _..._ (avoid breaking snake_case identifiers with underscore checks)
            if (text[i] == '*' || (text[i] == '_' && IsValidUnderscoreOpen(text, i)))
            {
                var markerChar = text[i];
                var end = FindClosingItalicMarker(text, i + 1, markerChar);
                if (end > i + 1)
                {
                    FlushPlain();
                    result.Add(new MarkdownItalicInline(ParseInlines(text[(i + 1)..end])));
                    i = end + 1;
                    continue;
                }
            }

            plainBuffer.Append(text[i]);
            i++;
        }

        FlushPlain();
        return result;
    }

    /// <summary>Returns <c>true</c> if the trimmed line begins a distinct Markdown block element.</summary>
    private static bool StartsNewBlock(string trimmedLine) =>
        trimmedLine.StartsWith("```", StringComparison.Ordinal)
        || trimmedLine.StartsWith('>')
        || HeadingRegex().IsMatch(trimmedLine)
        || HorizontalRuleRegex().IsMatch(trimmedLine)
        || UnorderedListRegex().IsMatch(trimmedLine)
        || OrderedListRegex().IsMatch(trimmedLine);

    /// <summary>Prevents mid-word underscores (such as <c>win_x64</c>) from triggering italic parsing.</summary>
    private static bool IsValidUnderscoreOpen(string text, int index)
    {
        var prevIsWord = index > 0 && char.IsLetterOrDigit(text[index - 1]);
        var nextIsSpace = index + 1 >= text.Length || char.IsWhiteSpace(text[index + 1]);
        return !prevIsWord && !nextIsSpace;
    }

    /// <summary>Finds the matching closing parenthesis for a Markdown link URL, respecting balanced nesting.</summary>
    private static int FindClosingParen(string text, int startIndex)
    {
        var depth = 1;
        for (var j = startIndex; j < text.Length; j++)
        {
            if (text[j] == '\\' && j + 1 < text.Length)
            {
                j++;
                continue;
            }

            if (text[j] == '(')
            {
                depth++;
            }
            else if (text[j] == ')')
            {
                depth--;
                if (depth == 0)
                {
                    return j;
                }
            }
        }

        return -1;
    }

    /// <summary>
    /// Finds the closing double marker (<c>**</c> or <c>__</c>), advancing to the end of a trailing
    /// triple run so nested emphasis like <c>**bold *italic***</c> closes cleanly.
    /// </summary>
    private static int FindClosingBoldMarker(string text, int startIndex, string marker)
    {
        var end = text.IndexOf(marker, startIndex, StringComparison.Ordinal);
        if (end < 0)
        {
            return -1;
        }

        var markerChar = marker[0];
        while (end + 2 < text.Length && text[end + 2] == markerChar)
        {
            end++;
        }

        return end;
    }

    /// <summary>Finds a closing single <c>*</c> or <c>_</c> marker that is not immediately escaped or inside a word.</summary>
    private static int FindClosingItalicMarker(string text, int startIndex, char marker)
    {
        for (var j = startIndex; j < text.Length; j++)
        {
            if (text[j] == '\\' && j + 1 < text.Length)
            {
                j++;
                continue;
            }

            if (text[j] != marker)
            {
                continue;
            }

            if (marker == '_' && j + 1 < text.Length && char.IsLetterOrDigit(text[j + 1]))
            {
                continue;
            }

            if (!char.IsWhiteSpace(text[j - 1]))
            {
                return j;
            }
        }

        return -1;
    }

    /// <summary>Validates that a Markdown link destination uses the HTTPS scheme.</summary>
    private static bool TryNormalizeHttpsUrl(string rawUrl, out string normalizedUrl)
    {
        if (Uri.TryCreate(rawUrl, UriKind.Absolute, out var uri)
            && string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            normalizedUrl = uri.AbsoluteUri;
            return true;
        }

        normalizedUrl = string.Empty;
        return false;
    }

    [GeneratedRegex(@"^(#{1,6})\s+(.+?)\s*#*$", RegexOptions.CultureInvariant)]
    private static partial Regex HeadingRegex();

    [GeneratedRegex(@"^(?:-\s*){3,}$|^(?:\*\s*){3,}$|^(?:_\s*){3,}$", RegexOptions.CultureInvariant)]
    private static partial Regex HorizontalRuleRegex();

    [GeneratedRegex(@"^[-*+]\s+(.+)$", RegexOptions.CultureInvariant)]
    private static partial Regex UnorderedListRegex();

    [GeneratedRegex(@"^\d+\.\s+(.+)$", RegexOptions.CultureInvariant)]
    private static partial Regex OrderedListRegex();
}
