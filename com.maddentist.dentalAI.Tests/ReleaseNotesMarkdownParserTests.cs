using com.maddentist.dentalAI.SharedUI.Helpers;
using Xunit;

namespace com.maddentist.dentalAI.Tests;

/// <summary>
/// Unit tests verifying <see cref="ReleaseNotesMarkdownParser"/> block parsing, inline formatting,
/// XSS-safe HTTPS link validation, snake_case preservation, and real DentalAI GitHub Release notes.
/// </summary>
public sealed class ReleaseNotesMarkdownParserTests
{
    /// <summary>Verifies null, empty, and whitespace inputs produce an empty block list.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   \r\n\t  ")]
    public void Parse_ReturnsEmpty_ForBlankInput(string? input)
    {
        var blocks = ReleaseNotesMarkdownParser.Parse(input);
        Assert.Empty(blocks);
    }

    /// <summary>Verifies parsing of the exact Markdown structure produced by <c>release-winui.yml</c>.</summary>
    [Fact]
    public void Parse_HandlesDentalAiGitHubReleaseNotes()
    {
        const string markdown = """
            ## DentalAI v15.00.0142 (WinUI 3 Per-User Installers)

            - **Windows Intel/AMD (x64):** `DentalAI-Setup-v15.00.0142-win-x64.exe`
            - **Windows ARM64:** `DentalAI-Setup-v15.00.0142-win-arm64.exe`

            ### Highlights / Nouveautés
            - **Offline PHI De-identification:** Local OCR redaction
            """;

        var blocks = ReleaseNotesMarkdownParser.Parse(markdown);

        Assert.Equal(4, blocks.Count);

        var h2 = Assert.IsType<MarkdownHeadingBlock>(blocks[0]);
        Assert.Equal(2, h2.Level);
        var h2Text = Assert.IsType<MarkdownTextInline>(Assert.Single(h2.Inlines));
        Assert.Equal("DentalAI v15.00.0142 (WinUI 3 Per-User Installers)", h2Text.Text);

        var firstList = Assert.IsType<MarkdownListBlock>(blocks[1]);
        Assert.False(firstList.IsOrdered);
        Assert.Equal(2, firstList.Items.Count);
        Assert.IsType<MarkdownBoldInline>(firstList.Items[0][0]);
        Assert.IsType<MarkdownTextInline>(firstList.Items[0][1]);
        var code = Assert.IsType<MarkdownCodeInline>(firstList.Items[0][2]);
        Assert.Equal("DentalAI-Setup-v15.00.0142-win-x64.exe", code.Code);

        var h3 = Assert.IsType<MarkdownHeadingBlock>(blocks[2]);
        Assert.Equal(3, h3.Level);

        var secondList = Assert.IsType<MarkdownListBlock>(blocks[3]);
        Assert.False(secondList.IsOrdered);
        Assert.Single(secondList.Items);
    }

    /// <summary>Verifies ordered lists, blockquotes, horizontal rules, and fenced code blocks.</summary>
    [Fact]
    public void Parse_HandlesOrderedListQuoteRuleAndCodeBlock()
    {
        const string markdown = """
            > Note: *Restart* after installing.

            ---

            1. First step
            2. Second step

            ```powershell
            dotnet test
            ```
            """;

        var blocks = ReleaseNotesMarkdownParser.Parse(markdown);

        Assert.Equal(4, blocks.Count);

        var quote = Assert.IsType<MarkdownBlockquoteBlock>(blocks[0]);
        Assert.Contains(quote.Inlines, i => i is MarkdownItalicInline);

        Assert.IsType<MarkdownHorizontalRuleBlock>(blocks[1]);

        var list = Assert.IsType<MarkdownListBlock>(blocks[2]);
        Assert.True(list.IsOrdered);
        Assert.Equal(2, list.Items.Count);

        var codeBlock = Assert.IsType<MarkdownCodeBlock>(blocks[3]);
        Assert.Equal("powershell", codeBlock.Language);
        Assert.Equal("dotnet test", codeBlock.Code);
    }

    /// <summary>Verifies only HTTPS links become <see cref="MarkdownLinkInline"/>; unsafe schemes degrade to text.</summary>
    [Fact]
    public void ParseInlines_AllowsHttpsAndRejectsUnsafeSchemes()
    {
        var safe = ReleaseNotesMarkdownParser.ParseInlines("[GitHub](https://github.com/maddentist/com.maddentist.dentalAI.WebUI)");
        var link = Assert.IsType<MarkdownLinkInline>(Assert.Single(safe));
        Assert.Equal("GitHub", link.Label);
        Assert.Equal("https://github.com/maddentist/com.maddentist.dentalAI.WebUI", link.Url);

        var unsafeJs = ReleaseNotesMarkdownParser.ParseInlines("[Click](javascript:alert(1))");
        var textJs = Assert.IsType<MarkdownTextInline>(Assert.Single(unsafeJs));
        Assert.Equal("Click", textJs.Text);

        var unsafeHttp = ReleaseNotesMarkdownParser.ParseInlines("[Plain](http://example.com)");
        var textHttp = Assert.IsType<MarkdownTextInline>(Assert.Single(unsafeHttp));
        Assert.Equal("Plain", textHttp.Text);
    }

    /// <summary>Verifies underscores inside identifiers (e.g., <c>teeth_fdi_seg.onnx</c>) are not italicized.</summary>
    [Fact]
    public void ParseInlines_PreservesSnakeCaseIdentifiers()
    {
        var inlines = ReleaseNotesMarkdownParser.ParseInlines("Updated teeth_fdi_seg.onnx model");
        var text = Assert.IsType<MarkdownTextInline>(Assert.Single(inlines));
        Assert.Equal("Updated teeth_fdi_seg.onnx model", text.Text);
    }

    /// <summary>Verifies nested emphasis (<c>**bold *italic***</c>) and escaped characters parse cleanly.</summary>
    [Fact]
    public void ParseInlines_HandlesNestedEmphasisAndEscapes()
    {
        var nested = ReleaseNotesMarkdownParser.ParseInlines("**bold *italic***");
        var bold = Assert.IsType<MarkdownBoldInline>(Assert.Single(nested));
        Assert.Contains(bold.Children, c => c is MarkdownItalicInline);

        var escaped = ReleaseNotesMarkdownParser.ParseInlines(@"Use \*literal\* stars");
        var text = Assert.IsType<MarkdownTextInline>(Assert.Single(escaped));
        Assert.Equal("Use *literal* stars", text.Text);
    }
}
