using System.Buffers.Binary;
using System.Text;
using com.maddentist.dentalAI.SharedUI.Helpers;
using Xunit;

namespace com.maddentist.dentalAI.Tests;

/// <summary>
/// Unit tests verifying <see cref="RadiographPhiDetector"/> bilingual EN/FR PHI parsing,
/// PNG/JPEG metadata extraction, safe perimeter crop bounds calculation, and anonymized filenames.
/// </summary>
public sealed class RadiographPhiDetectorTests
{
    /// <summary>
    /// Verifies extraction of explicitly labeled French panoramic radiograph headers
    /// (<c>NOM</c>, <c>PRÉNOM</c>, <c>Né le</c>, <c>IPP</c>) into canonical ephemeral fields.
    /// </summary>
    [Fact]
    public void ParsePatientInfo_FrenchLabeledHeaders_ExtractsAllFields()
    {
        string[] lines =
        [
            "NOM: DUPONT",
            "PRÉNOM: Jean-Luc",
            "Né le 12/05/1984",
            "IPP: 482910",
            "68 kV 8 mA 14.2 s Planmeca"
        ];

        var info = RadiographPhiDetector.ParsePatientInfo(lines, referenceYear: 2026);

        Assert.Equal("DUPONT", info.FamilyName);
        Assert.Equal("Jean-Luc", info.FirstName);
        Assert.Equal("1984-05-12", info.DateOfBirth);
        Assert.Equal("482910", info.PatientId);
        Assert.True(info.HasAnyField);
    }

    /// <summary>
    /// Verifies extraction of English combined <c>Patient: LAST, First</c> headers while ignoring
    /// acquisition/exam dates and X-ray exposure parameters.
    /// </summary>
    [Fact]
    public void ParsePatientInfo_EnglishHeaders_IgnoresExamDateAndTechnicalLines()
    {
        string[] lines =
        [
            "Patient: SMITH, Alice",
            "DOB: 1990-07-23",
            "Pat ID: MRN-9921",
            "Exam Date: 2026-12-31",
            "72 kV 10 mA DAP 84 mGy cm2"
        ];

        var info = RadiographPhiDetector.ParsePatientInfo(lines, referenceYear: 2026);

        Assert.Equal("SMITH", info.FamilyName);
        Assert.Equal("Alice", info.FirstName);
        Assert.Equal("1990-07-23", info.DateOfBirth);
        Assert.Equal("MRN-9921", info.PatientId);
    }

    /// <summary>
    /// Verifies unlabeled radiology burn-ins (<c>UPPERCASE Firstname</c> + European birth date)
    /// are detected while technical manufacturer lines are ignored.
    /// </summary>
    [Fact]
    public void ParsePatientInfo_UnlabeledBurnIn_ParsesNameAndBirthDate()
    {
        string[] lines =
        [
            "Sirona Sidexis OPG 70 kV",
            "MARTIN Sophie",
            "04.11.1978"
        ];

        var info = RadiographPhiDetector.ParsePatientInfo(lines, referenceYear: 2026);

        Assert.Equal("MARTIN", info.FamilyName);
        Assert.Equal("Sophie", info.FirstName);
        Assert.Equal("1978-11-04", info.DateOfBirth);
        Assert.Null(info.PatientId);
    }

    /// <summary>
    /// Verifies pure C# extraction of uncompressed PNG <c>tEXt</c> metadata chunks.
    /// </summary>
    [Fact]
    public void ExtractEmbeddedTextMetadata_ReadsPngTextChunk()
    {
        // Construct a minimal synthetic PNG header + tEXt chunk (`Patient\0DUPONT Jean`) + IEND chunk.
        using var ms = new MemoryStream();
        ms.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        var payload = Encoding.Latin1.GetBytes("Patient\0DUPONT Jean");
        var lenBuf = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(lenBuf, (uint)payload.Length);
        ms.Write(lenBuf);
        ms.Write(Encoding.ASCII.GetBytes("tEXt"));
        ms.Write(payload);
        ms.Write([0, 0, 0, 0]); // Placeholder CRC
        ms.Write([0, 0, 0, 0]);
        ms.Write(Encoding.ASCII.GetBytes("IEND"));
        ms.Write([0, 0, 0, 0]);

        var meta = RadiographPhiDetector.ExtractEmbeddedTextMetadata(ms.ToArray());

        Assert.Single(meta);
        Assert.Equal("Patient: DUPONT Jean", meta[0]);
    }

    /// <summary>
    /// Verifies pure C# extraction of JPEG <c>COM</c> comment segments.
    /// </summary>
    [Fact]
    public void ExtractEmbeddedTextMetadata_ReadsJpegCommentSegment()
    {
        using var ms = new MemoryStream();
        ms.Write([0xFF, 0xD8]); // SOI
        var commentBytes = Encoding.UTF8.GetBytes("ID: 554433");
        ms.Write([0xFF, 0xFE]); // COM
        var lenBuf = new byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(lenBuf, (ushort)(commentBytes.Length + 2));
        ms.Write(lenBuf);
        ms.Write(commentBytes);
        ms.Write([0xFF, 0xD9]); // EOI

        var meta = RadiographPhiDetector.ExtractEmbeddedTextMetadata(ms.ToArray());

        Assert.Single(meta);
        Assert.Equal("Comment: ID: 554433", meta[0]);
    }

    /// <summary>
    /// Verifies that <see cref="RadiographPhiDetector.ComputeSuggestedMarginCrop"/> returns clean
    /// crop bounds when selected boxes sit strictly in outer top/bottom bands, and returns <c>null</c>
    /// when any selected box extends into the central dental arch.
    /// </summary>
    [Fact]
    public void ComputeSuggestedMarginCrop_AllowsSafeOuterStripsAndBlocksInteriorBoxes()
    {
        var topBox = new PhiRegionBox("ocr-1", 40, 15, 420, 62, "DUPONT Jean", 92, PhiRegionKind.PatientInfo, IsSelected: true);
        var bottomBox = new PhiRegionBox("ocr-2", 50, 945, 380, 985, "ID: 12345", 90, PhiRegionKind.PatientInfo, IsSelected: true);

        var crop = RadiographPhiDetector.ComputeSuggestedMarginCrop(2000, 1000, [topBox, bottomBox]);

        Assert.NotNull(crop);
        Assert.Equal(0, crop.Left);
        Assert.Equal(2000, crop.Right);
        Assert.Equal(70, crop.Top);      // 62 + 8px safety padding
        Assert.Equal(937, crop.Bottom);  // 945 - 8px safety padding

        // Adding a box inside the central dental arch disables margin cropping so teeth are never cut.
        var interiorBox = new PhiRegionBox("manual-1", 800, 450, 1050, 560, string.Empty, 100, PhiRegionKind.ManualRedaction, IsSelected: true, IsManual: true);
        var blocked = RadiographPhiDetector.ComputeSuggestedMarginCrop(2000, 1000, [topBox, interiorBox]);
        Assert.Null(blocked);
    }

    /// <summary>
    /// Verifies that <see cref="RadiographPhiDetector.BuildDeidentifiedFileName"/> produces a neutral
    /// anonymized PNG filename derived strictly from the de-identified content hash.
    /// </summary>
    [Fact]
    public void BuildDeidentifiedFileName_UsesAnonymizedHashPrefix()
    {
        var fileName = RadiographPhiDetector.BuildDeidentifiedFileName("A1B2C3D4E5F600112233");
        Assert.Equal("opg_deidentified_a1b2c3d4.png", fileName);
    }

    /// <summary>
    /// Verifies that <see cref="RadiographPhiDetector.IsPlausibleBurnedInText"/> rejects classic
    /// Tesseract bone/shadow noise hallucinations while keeping genuine burned-in patient headers.
    /// </summary>
    [Theory]
    [InlineData("| _ / . -", 88, 120, 24, false)]        // Punctuation soup
    [InlineData("lll", 90, 60, 22, false)]               // Repeated single-character artifact
    [InlineData("vv", 85, 45, 20, false)]                // Too few alphanumeric characters
    [InlineData("xzq tbr", 78, 140, 24, false)]          // Consonant-only gibberish
    [InlineData("Random noise", 50, 160, 24, false)]    // Below minimum confidence
    [InlineData("DUPONT Jean", 90, 240, 180, false)]     // Implausibly tall box (>10% of 1300px height)
    [InlineData("DUPONT Jean", 62, 220, 32, true)]       // Valid patient name burn-in
    [InlineData("DOB: 12/05/1984", 75, 240, 28, true)]   // Valid DOB burn-in
    [InlineData("IPP: 482910", 72, 180, 28, true)]       // Valid patient ID burn-in
    [InlineData("Cabinet Dentaire", 82, 260, 30, true)]  // Valid clinic overlay text
    [InlineData("70 kV 8 mA", 74, 150, 24, true)]        // Valid technical overlay text
    public void IsPlausibleBurnedInText_FiltersNoiseAndKeepsRealText(
        string text,
        double confidence,
        double boxWidth,
        double boxHeight,
        bool expected)
    {
        var actual = RadiographPhiDetector.IsPlausibleBurnedInText(
            text, confidence, boxWidth, boxHeight, imageWidth: 2700, imageHeight: 1300);
        Assert.Equal(expected, actual);
    }
}
