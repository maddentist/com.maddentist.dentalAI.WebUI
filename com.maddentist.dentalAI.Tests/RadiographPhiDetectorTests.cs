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
    /// Verifies extraction and <see cref="PhiRegionKind.PatientInfo"/> classification of DICOM
    /// caret-separated burned-in patient names (<c>NAME^^First Name</c>, <c>NAME^FIRST</c>).
    /// </summary>
    [Fact]
    public void ParsePatientInfo_DicomCaretSeparatedName_ExtractsAndClassifiesAsPatientInfo()
    {
        string[] lines =
        [
            "DUPONT^^Jean-Luc",
            "12/05/1984",
            "70 kV 8 mA OPG"
        ];

        var info = RadiographPhiDetector.ParsePatientInfo(lines, referenceYear: 2026);

        Assert.Equal("DUPONT", info.FamilyName);
        Assert.Equal("Jean-Luc", info.FirstName);
        Assert.Equal("1984-05-12", info.DateOfBirth);
        Assert.Equal(PhiRegionKind.PatientInfo, RadiographPhiDetector.ClassifyOcrLine("DUPONT^^Jean-Luc"));
        Assert.Equal(PhiRegionKind.PatientInfo, RadiographPhiDetector.ClassifyOcrLine("DE LA TOUR^^MARIE CLAIRE"));
        Assert.Equal(PhiRegionKind.OverlayText, RadiographPhiDetector.ClassifyOcrLine("70 kV 8 mA OPG"));
    }

    /// <summary>
    /// Verifies that spaced DICOM carets and common OCR look-alike separators
    /// (<c>^ ^</c>, <c>~ ~</c>, <c>" "</c>, <c>* *</c>) classify as <see cref="PhiRegionKind.PatientInfo"/>.
    /// </summary>
    [Theory]
    [InlineData("DERBANNE^ ^Mathieu")]
    [InlineData("DERBANNE~ ~Mathieu")]
    [InlineData("DERBANNE\" \"Mathieu")]
    [InlineData("DERBANNE* *Mathieu")]
    public void ClassifyOcrLine_SpacedCaretAndOcrVariants_ClassifyAsPatientInfo(string line)
    {
        Assert.Equal(PhiRegionKind.PatientInfo, RadiographPhiDetector.ClassifyOcrLine(line));
    }

    /// <summary>
    /// Verifies parsing of the real-world header shape with a spaced DICOM caret separator,
    /// European DOB, and technical coordinate line.
    /// </summary>
    [Fact]
    public void ParsePatientInfo_SpacedDicomCaretHeader_ExtractsNameAndDob()
    {
        string[] lines =
        [
            "DERBANNE^ ^Mathieu",
            "17/09/1975",
            "X:1243 Y:5464"
        ];

        var info = RadiographPhiDetector.ParsePatientInfo(lines, referenceYear: 2026);

        Assert.Equal("DERBANNE", info.FamilyName);
        Assert.Equal("Mathieu", info.FirstName);
        Assert.Equal("1975-09-17", info.DateOfBirth);
    }

    /// <summary>
    /// Verifies that <see cref="RadiographPhiDetector.PropagatePatientInfoToHeaderBlock"/> upgrades
    /// vertically adjacent non-technical lines (garbled name and coordinate overlay) to
    /// <see cref="PhiRegionKind.PatientInfo"/> while keeping technical exposure lines and distant
    /// clinic overlays as <see cref="PhiRegionKind.OverlayText"/>.
    /// </summary>
    [Fact]
    public void PropagatePatientInfoToHeaderBlock_UpgradesAdjacentNonTechnicalLinesOnly()
    {
        PhiRegionBox[] input =
        [
            new("ocr-1", 50, 40, 650, 95, "DERBANNEA AMathieu", 80, PhiRegionKind.OverlayText, IsSelected: true),
            new("ocr-2", 50, 105, 370, 160, "17/09/1975", 92, PhiRegionKind.PatientInfo, IsSelected: true),
            new("ocr-3", 50, 170, 440, 225, "X:1243 Y:5464", 85, PhiRegionKind.OverlayText, IsSelected: true),
            new("ocr-4", 50, 235, 300, 285, "70 kV 8 mA", 90, PhiRegionKind.OverlayText, IsSelected: true),
            new("ocr-5", 1500, 880, 1900, 920, "Cabinet Dentaire", 88, PhiRegionKind.OverlayText, IsSelected: true)
        ];

        var output = RadiographPhiDetector.PropagatePatientInfoToHeaderBlock(input);

        Assert.Equal(PhiRegionKind.PatientInfo, output[0].Kind);
        Assert.Equal(PhiRegionKind.PatientInfo, output[1].Kind);
        Assert.Equal(PhiRegionKind.PatientInfo, output[2].Kind);
        Assert.Equal(PhiRegionKind.OverlayText, output[3].Kind);
        Assert.Equal(PhiRegionKind.OverlayText, output[4].Kind);

        // Input array must remain untouched.
        Assert.Equal(PhiRegionKind.OverlayText, input[0].Kind);
        Assert.Equal(PhiRegionKind.OverlayText, input[2].Kind);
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
    [InlineData("Random noise", 50, 160, 24, false)]    // Below minimum confidence for generic text
    [InlineData("X:1243 Y:5464", 48, 380, 52, true)]    // Lower-confidence numeric/coordinate overlay
    [InlineData("X;1234 Y;4567", 48, 380, 52, true)]    // OCR semicolon variant of coordinate overlay
    [InlineData("DUPONT Jean", 90, 240, 320, false)]     // Implausibly tall box (>22% of 1300px height)
    [InlineData("DUPONT^^Mathieu", 52, 680, 165, true)]  // Large bold 75pt DICOM-caret patient name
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

    /// <summary>
    /// Verifies that <see cref="RadiographPhiDetector.IsPatientIdentifyingMetadata"/> flags embedded
    /// patient headers while ignoring benign software/encoder metadata chunks.
    /// </summary>
    [Theory]
    [InlineData("Patient: DUPONT Jean", true)]
    [InlineData("Comment: ID: 554433", true)]
    [InlineData("dc:description: Né le 12/05/1984", true)]
    [InlineData("PatientName: Unknown", true)]
    [InlineData("Software: Adobe Photoshop 2024", false)]
    [InlineData("Comment: CREATOR: gd-jpeg v1.0", false)]
    [InlineData("Author: Planmeca Romexis", false)]
    [InlineData("", false)]
    public void IsPatientIdentifyingMetadata_DistinguishesPhiFromBenignMetadata(string entry, bool expected)
    {
        Assert.Equal(expected, RadiographPhiDetector.IsPatientIdentifyingMetadata(entry));
    }

    /// <summary>
    /// Verifies that <see cref="RadiographPhiDetector.IsHorizontalRegion"/> distinguishes horizontal
    /// text lines from vertically oriented side-margin manufacturer labels.
    /// </summary>
    [Theory]
    [InlineData(10, 10, 260, 42, true)]    // Horizontal text line
    [InlineData(10, 10, 50, 50, true)]     // Square token
    [InlineData(12, 180, 44, 420, false)]  // Vertical manufacturer label on side margin
    public void IsHorizontalRegion_DistinguishesHorizontalFromVerticalBoxes(
        double x1, double y1, double x2, double y2, bool expected)
    {
        var box = new PhiRegionBox("ocr-1", x1, y1, x2, y2, "Planmeca", 88, PhiRegionKind.OverlayText, IsSelected: true);
        Assert.Equal(expected, RadiographPhiDetector.IsHorizontalRegion(box));
    }

    /// <summary>
    /// Verifies that <see cref="RadiographPhiDetector.EvaluateUnresolvedPhi"/> flags all horizontal
    /// OCR text regions, <see cref="PhiRegionKind.PatientInfo"/> regions, and patient-identifying
    /// metadata while ignoring vertically oriented side-margin overlays and benign encoder metadata.
    /// </summary>
    [Fact]
    public void EvaluateUnresolvedPhi_FlagsHorizontalTextAndExemptsVerticalSideLabels()
    {
        var verticalLogo = new PhiRegionBox("ocr-v", 10, 200, 38, 420, "Planmeca", 86, PhiRegionKind.OverlayText, IsSelected: false);
        var horizOverlay = new PhiRegionBox("ocr-h", 10, 10, 220, 36, "Cabinet Dentaire", 86, PhiRegionKind.OverlayText, IsSelected: true);
        var phiBox = new PhiRegionBox("ocr-p", 10, 40, 260, 68, "DUPONT Jean", 91, PhiRegionKind.PatientInfo, IsSelected: true);

        // Vertical side-margin manufacturer label + benign encoder metadata => clean (no warning).
        var clean = RadiographPhiDetector.EvaluateUnresolvedPhi([verticalLogo], ["Software: GIMP 2.10"]);
        Assert.False(clean.HasUnresolvedPhi);
        Assert.Equal(0, clean.TotalCount);

        // Horizontal overlay + PatientInfo + patient metadata => all three flagged.
        var flagged = RadiographPhiDetector.EvaluateUnresolvedPhi(
            [verticalLogo, horizOverlay, phiBox],
            ["Software: GIMP 2.10", "Patient: DUPONT Jean"]);
        Assert.True(flagged.HasUnresolvedPhi);
        Assert.Equal(2, flagged.UnresolvedRegions.Count);
        Assert.Single(flagged.UnresolvedMetadata);
        Assert.Equal(3, flagged.TotalCount);
    }

    /// <summary>
    /// Verifies that <see cref="RadiographPhiDetector.ComputeRemainingRegionsAfterApply"/> clears
    /// regions covered by selected IDs, manual black boxes (including multi-box unions), or outer-margin
    /// crops, while keeping and rebasing any uncovered region so the warning persists until resolved.
    /// </summary>
    [Fact]
    public void ComputeRemainingRegionsAfterApply_TracksCoveredCroppedAndRemainingRegions()
    {
        var nameBox = new PhiRegionBox("ocr-1", 40, 15, 320, 50, "DUPONT Jean", 92, PhiRegionKind.PatientInfo, IsSelected: true);
        var dobBox = new PhiRegionBox("ocr-2", 40, 940, 300, 980, "DOB: 12/05/1984", 89, PhiRegionKind.PatientInfo, IsSelected: true);

        // Case 1: Only nameBox redacted -> dobBox remains unresolved.
        var afterPartial = RadiographPhiDetector.ComputeRemainingRegionsAfterApply(
            [nameBox, dobBox],
            DeidentificationMode.RedactBlackBoxes,
            [nameBox],
            cropBounds: null);
        Assert.Single(afterPartial);
        Assert.Equal("ocr-2", afterPartial[0].Id);
        Assert.True(afterPartial[0].IsSelected);

        // Case 2: Both covered by two manual boxes forming a union over dobBox + exact ID for nameBox -> clean.
        var manualLeft = new PhiRegionBox("manual-1", 35, 935, 175, 985, string.Empty, 100, PhiRegionKind.ManualRedaction, IsSelected: true, IsManual: true);
        var manualRight = new PhiRegionBox("manual-2", 170, 935, 305, 985, string.Empty, 100, PhiRegionKind.ManualRedaction, IsSelected: true, IsManual: true);
        var afterManualUnion = RadiographPhiDetector.ComputeRemainingRegionsAfterApply(
            [nameBox, dobBox],
            DeidentificationMode.RedactBlackBoxes,
            [nameBox, manualLeft, manualRight],
            cropBounds: null);
        Assert.Empty(afterManualUnion);

        // Case 3: Top margin cropped (removing nameBox) while dobBox sits inside kept crop -> dobBox is rebased.
        var cropTopOnly = new CropBounds(Left: 0, Top: 60, Right: 2000, Bottom: 1000);
        var afterTopCrop = RadiographPhiDetector.ComputeRemainingRegionsAfterApply(
            [nameBox, dobBox],
            DeidentificationMode.CropMargins,
            [],
            cropTopOnly);
        Assert.Single(afterTopCrop);
        Assert.Equal("ocr-2", afterTopCrop[0].Id);
        Assert.Equal(880, afterTopCrop[0].Y1);
        Assert.Equal(920, afterTopCrop[0].Y2);
    }
}
