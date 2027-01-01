using System.Text.Json;
using System.Text.RegularExpressions;
using Xunit;

namespace com.maddentist.dentalAI.Tests;

/// <summary>
/// Guard tests verifying DentalAI's 100% offline runtime asset manifest (<c>offline-assets.json</c>),
/// strict alphabetical Material Symbols ordering, complete icon coverage across Razor files,
/// and absence of external CDN URLs in the generated local <c>fonts.css</c> stylesheet.
/// </summary>
public sealed class OfflineAssetsManifestTests
{
    /// <summary>
    /// Locates the <c>dentalAI.UI</c> repository root by walking upward from the test assembly directory.
    /// </summary>
    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "offline-assets.json")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate dentalAI.UI repository root containing offline-assets.json.");
    }

    /// <summary>
    /// Verifies that <c>offline-assets.json</c> lists every static Material Symbol icon referenced
    /// across all SharedUI Razor components in strict alphabetical order with no duplicates.
    /// </summary>
    [Fact]
    public void OfflineAssetsManifest_IconsAreStrictlyAlphabeticalAndCoverAllRazorComponents()
    {
        var repoRoot = FindRepoRoot();
        var jsonPath = Path.Combine(repoRoot, "offline-assets.json");
        using var doc = JsonDocument.Parse(File.ReadAllText(jsonPath));

        var icons = doc.RootElement
            .GetProperty("fonts")
            .GetProperty("materialSymbolIcons")
            .EnumerateArray()
            .Select(e => e.GetString()!)
            .ToList();

        Assert.NotEmpty(icons);

        // Verify strict alphabetical ordering and zero duplicates (required by Google Fonts subsetting API).
        var sortedDistinct = icons.Distinct(StringComparer.Ordinal).OrderBy(x => x, StringComparer.Ordinal).ToList();
        Assert.Equal(sortedDistinct, icons);

        // Scan all SharedUI .razor files for static <span class="material-symbols-rounded">icon_name</span> usages.
        var sharedUiDir = Path.Combine(repoRoot, "com.maddentist.dentalAI.SharedUI");
        var iconRegex = new Regex(
            @"<span\b[^>]*material-symbols-rounded[^>]*>\s*([a-z][a-z0-9_]*)\s*</span>",
            RegexOptions.Compiled);

        var iconSet = icons.ToHashSet(StringComparer.Ordinal);
        foreach (var razorFile in Directory.EnumerateFiles(sharedUiDir, "*.razor", SearchOption.AllDirectories))
        {
            var content = File.ReadAllText(razorFile);
            foreach (Match match in iconRegex.Matches(content))
            {
                var iconName = match.Groups[1].Value;
                Assert.True(
                    iconSet.Contains(iconName),
                    $"Icon '{iconName}' used in {Path.GetFileName(razorFile)} is missing from offline-assets.json.");
            }
        }
    }

    /// <summary>
    /// Verifies that vendored offline ONNX Runtime Web and local WOFF2 font assets exist on disk
    /// and that <c>fonts.css</c> contains zero external <c>http://</c> or <c>https://</c> URLs.
    /// </summary>
    [Fact]
    public void VendoredOfflineAssets_ExistLocallyWithNoExternalFontUrls()
    {
        var repoRoot = FindRepoRoot();
        var libDir = Path.Combine(repoRoot, "com.maddentist.dentalAI.SharedUI", "wwwroot", "lib");

        var ortDir = Path.Combine(libDir, "onnxruntime-web");
        var ortScript = Path.Combine(ortDir, "ort.webgpu.min.js");
        var ortManifest = Path.Combine(ortDir, "manifest.json");
        var fontsCss = Path.Combine(libDir, "fonts", "fonts.css");
        var fontsManifest = Path.Combine(libDir, "fonts", "manifest.json");

        Assert.True(File.Exists(ortScript), $"Missing vendored ONNX Runtime Web script: {ortScript}");
        Assert.True(File.Exists(ortManifest), $"Missing ONNX Runtime Web manifest: {ortManifest}");
        Assert.True(File.Exists(fontsCss), $"Missing vendored offline fonts stylesheet: {fontsCss}");
        Assert.True(File.Exists(fontsManifest), $"Missing offline fonts manifest: {fontsManifest}");

        // Verify the vendored manifest declares a `.js` glue alias (for BlazorWebView MIME safety)
        // and a `.wasm` binary, and that both exist on disk.
        using var ortManifestDoc = JsonDocument.Parse(File.ReadAllText(ortManifest));
        var mjsFile = ortManifestDoc.RootElement.GetProperty("mjsFile").GetString()!;
        var wasmFile = ortManifestDoc.RootElement.GetProperty("wasmFile").GetString()!;
        Assert.EndsWith(".js", mjsFile, StringComparison.OrdinalIgnoreCase);
        Assert.EndsWith(".wasm", wasmFile, StringComparison.OrdinalIgnoreCase);
        Assert.True(File.Exists(Path.Combine(ortDir, mjsFile)), $"Missing ONNX Runtime Web JS glue module: {mjsFile}");
        Assert.True(File.Exists(Path.Combine(ortDir, wasmFile)), $"Missing ONNX Runtime Web WASM binary: {wasmFile}");

        var cssContent = File.ReadAllText(fontsCss);
        Assert.DoesNotContain("https://", cssContent, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("http://", cssContent, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Material Symbols Rounded", cssContent, StringComparison.Ordinal);
        Assert.Contains("Roboto", cssContent, StringComparison.Ordinal);

        // Verify the official unaltered Buy Me a Coffee button image is bundled locally for offline use.
        var bmcImage = Path.Combine(repoRoot, "com.maddentist.dentalAI.SharedUI", "wwwroot", "images", "bmc-default-yellow.png");
        Assert.True(File.Exists(bmcImage), $"Missing bundled official Buy Me a Coffee button image: {bmcImage}");
        Assert.True(new FileInfo(bmcImage).Length > 0, "Bundled Buy Me a Coffee button image is empty.");

        // Verify vendored offline Tesseract.js OCR runtime + EN/FR traineddata exist locally.
        var tessDir = Path.Combine(libDir, "tesseract");
        Assert.True(File.Exists(Path.Combine(tessDir, "tesseract.min.js")), "Missing vendored tesseract.min.js");
        Assert.True(File.Exists(Path.Combine(tessDir, "worker.min.js")), "Missing vendored Tesseract worker.min.js");
        Assert.True(File.Exists(Path.Combine(tessDir, "eng.traineddata.gz")), "Missing vendored eng.traineddata.gz");
        Assert.True(File.Exists(Path.Combine(tessDir, "fra.traineddata.gz")), "Missing vendored fra.traineddata.gz");
        Assert.True(File.Exists(Path.Combine(tessDir, "manifest.json")), "Missing vendored Tesseract manifest.json");
    }
}
