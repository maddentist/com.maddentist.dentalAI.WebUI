using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace com.maddentist.dentalAI.SharedUI.Helpers;

/// <summary>
/// Ephemeral patient identification details temporarily extracted from an inserted panoramic
/// radiograph (via offline OCR or file metadata) for single-session use in the Clinical Summary Report.
/// Never persisted to disk, IndexedDB, or application settings.
/// </summary>
/// <param name="FamilyName">Extracted patient family/last name, or <c>null</c> if undetected.</param>
/// <param name="FirstName">Extracted patient first/given name, or <c>null</c> if undetected.</param>
/// <param name="DateOfBirth">Normalized ISO birth date (<c>yyyy-MM-dd</c>), or <c>null</c> if undetected.</param>
/// <param name="PatientId">Extracted patient chart / IPP / MRN identifier, or <c>null</c> if undetected.</param>
public sealed record EphemeralPatientInfo(
    string? FamilyName,
    string? FirstName,
    string? DateOfBirth,
    string? PatientId)
{
    /// <summary>Returns <c>true</c> when at least one patient identification field is populated.</summary>
    public bool HasAnyField =>
        !string.IsNullOrWhiteSpace(FamilyName) ||
        !string.IsNullOrWhiteSpace(FirstName) ||
        !string.IsNullOrWhiteSpace(DateOfBirth) ||
        !string.IsNullOrWhiteSpace(PatientId);

    /// <summary>Shared empty instance with all fields blank.</summary>
    public static EphemeralPatientInfo Empty { get; } = new(null, null, null, null);
}

/// <summary>
/// Classification of a detected or manually drawn region on a panoramic radiograph.
/// </summary>
public enum PhiRegionKind
{
    /// <summary>OCR line matching patient-identifying information (name, DOB, patient ID).</summary>
    PatientInfo,

    /// <summary>Other burned-in border text (clinic name, exam date, machine parameters).</summary>
    OverlayText,

    /// <summary>Custom redaction box manually drawn by the clinician.</summary>
    ManualRedaction
}

/// <summary>
/// Strategy used to remove burned-in text overlays from the working radiograph.
/// </summary>
public enum DeidentificationMode
{
    /// <summary>Paints solid opaque black (<c>#000000</c>) over selected boxes while preserving original dimensions.</summary>
    RedactBlackBoxes,

    /// <summary>Crops outer perimeter bands containing text (and blacks out any remaining interior manual boxes).</summary>
    CropMargins
}

/// <summary>
/// Single detected OCR text line or clinician-drawn redaction rectangle in native radiograph pixels.
/// </summary>
/// <param name="Id">Stable UI identifier for toggling selection.</param>
/// <param name="X1">Left coordinate in native image pixels.</param>
/// <param name="Y1">Top coordinate in native image pixels.</param>
/// <param name="X2">Right coordinate in native image pixels.</param>
/// <param name="Y2">Bottom coordinate in native image pixels.</param>
/// <param name="Text">OCR-recognized text (empty for manually drawn redaction boxes).</param>
/// <param name="Confidence">OCR confidence score in <c>0..100</c> (<c>100</c> for manual boxes).</param>
/// <param name="Kind">Semantic classification of the region.</param>
/// <param name="IsSelected">When <c>true</c>, this region will be redacted or cropped.</param>
/// <param name="IsManual"><c>true</c> when drawn manually by the clinician.</param>
public sealed record PhiRegionBox(
    string Id,
    double X1,
    double Y1,
    double X2,
    double Y2,
    string Text,
    double Confidence,
    PhiRegionKind Kind,
    bool IsSelected,
    bool IsManual = false);

/// <summary>
/// Pixel crop rectangle retained after trimming outer margin strips that contain burned-in text.
/// </summary>
/// <param name="Left">Left pixel coordinate to keep (inclusive).</param>
/// <param name="Top">Top pixel coordinate to keep (inclusive).</param>
/// <param name="Right">Right pixel coordinate to keep (exclusive).</param>
/// <param name="Bottom">Bottom pixel coordinate to keep (exclusive).</param>
public sealed record CropBounds(int Left, int Top, int Right, int Bottom)
{
    /// <summary>Resulting cropped width in pixels.</summary>
    public int Width => Math.Max(0, Right - Left);

    /// <summary>Resulting cropped height in pixels.</summary>
    public int Height => Math.Max(0, Bottom - Top);
}

/// <summary>
/// Summarizes unresolved patient-identifying findings remaining on the active radiograph
/// (burned-in <see cref="PhiRegionKind.PatientInfo"/> OCR regions and/or patient-identifying file metadata).
/// </summary>
/// <param name="UnresolvedRegions">Detected <see cref="PhiRegionKind.PatientInfo"/> regions not yet redacted or cropped.</param>
/// <param name="UnresolvedMetadata">Embedded file metadata entries coherent with patient identification data not yet stripped.</param>
public sealed record UnresolvedPhiSummary(
    IReadOnlyList<PhiRegionBox> UnresolvedRegions,
    IReadOnlyList<string> UnresolvedMetadata)
{
    /// <summary>Returns <c>true</c> when at least one unresolved patient-identifying region or metadata entry remains.</summary>
    public bool HasUnresolvedPhi => UnresolvedRegions.Count > 0 || UnresolvedMetadata.Count > 0;

    /// <summary>Total count of unresolved patient-identifying items (regions plus metadata entries).</summary>
    public int TotalCount => UnresolvedRegions.Count + UnresolvedMetadata.Count;

    /// <summary>Shared clean summary with zero unresolved patient-identifying findings.</summary>
    public static UnresolvedPhiSummary None { get; } = new([], []);
}

/// <summary>
/// Pure helper providing offline PNG/JPEG metadata inspection, bilingual EN/FR clinical PHI parsing
/// (family name, first name, date of birth, patient ID), safe perimeter crop calculation, and
/// anonymized training PNG filename generation.
/// </summary>
public static partial class RadiographPhiDetector
{
    /// <summary>Maximum outer top/bottom height fraction (22%) eligible for safe anatomical margin cropping.</summary>
    private const double MaxSafeVerticalCropFraction = 0.22;

    /// <summary>Maximum outer left/right width fraction (14%) eligible for safe anatomical margin cropping.</summary>
    private const double MaxSafeHorizontalCropFraction = 0.14;

    /// <summary>Extra pixel safety padding added around cropped text edges so anti-aliased glyphs never linger.</summary>
    private const int CropSafetyPaddingPx = 8;

    /// <summary>Minimum fraction of a detected PHI box's area that must be covered or cropped away to count as resolved.</summary>
    private const double MinRedactionCoverageFraction = 0.85;

    /// <summary>
    /// Compiled word-boundary regex matching technical X-ray exposure or manufacturer tokens
    /// (uses whole-word boundaries so names like "MARTIN" or "MATHIEU" never match "ma").
    /// </summary>
    [GeneratedRegex(@"(?i)(?:\b(?:kv|kvp|ma|mas|mgy|dap|cm2|opg|pan|panoramic|planmeca|sirona|sidexis|carestream|morita|vatech|owandy|acteon|kavo|gendex|instrumentarium|fona|magnification|zoom|exposure|dose|sec|dicom|dentalai)\b|\b1:[12](?:\.\d+)?\b)")]
    private static partial Regex TechnicalTextRegex();

    /// <summary>Regex matching labeled patient ID tokens across English and French dental software.</summary>
    [GeneratedRegex(@"(?i)\b(?:patient\s*id|pat\.?\s*id|pid|ipp|mrn|id\s*patient|n[°o]\s*dossier|dossier|chart|id)\s*[:#=\-]?\s*([A-Z0-9][A-Z0-9\-/_]{2,24})\b")]
    private static partial Regex PatientIdRegex();

    /// <summary>Regex matching labeled birth date strings across English and French conventions.</summary>
    [GeneratedRegex(@"(?i)\b(?:dob|d\.?o\.?b\.?|birth(?:\s*date)?|born|n[eé](?:\(e\)|e)?\s*le|ddn|date\s+de\s+naissance|naissance)\s*[:=\-]?\s*(\d{4}[-/.]\d{1,2}[-/.]\d{1,2}|\d{1,2}[-/.]\d{1,2}[-/.]\d{2,4})")]
    private static partial Regex LabeledDobRegex();

    /// <summary>Regex matching unlabeled dates in ISO (<c>YYYY-MM-DD</c>) or European/US (<c>DD/MM/YYYY</c>) formats.</summary>
    [GeneratedRegex(@"\b(\d{4}[-/.]\d{1,2}[-/.]\d{1,2}|\d{1,2}[-/.]\d{1,2}[-/.]\d{4})\b")]
    private static partial Regex AnyDateRegex();

    /// <summary>Regex matching acquisition/exam date labels so exam dates are not mistaken for DOB.</summary>
    [GeneratedRegex(@"(?i)\b(?:exam|acq|acquisition|study|date\s+exam|taken|captured|created|radiograph|opg)\b")]
    private static partial Regex ExamDateContextRegex();

    /// <summary>Regex matching explicit family/last name labels.</summary>
    [GeneratedRegex(@"(?i)\b(?:family\s*name|last\s*name|surname|nom(?:\s+de\s+famille)?)\s*[:=\-]\s*([A-Za-zÀ-ÖØ-öø-ÿ'\-]{2,}(?:\s+[A-Za-zÀ-ÖØ-ÿ'\-]{2,})?)")]
    private static partial Regex LabeledFamilyNameRegex();

    /// <summary>Regex matching explicit first/given name labels.</summary>
    [GeneratedRegex(@"(?i)\b(?:first\s*name|given\s*name|pr[eé]nom)\s*[:=\-]\s*([A-Za-zÀ-ÖØ-ÿ'\-]{2,}(?:\s+[A-Za-zÀ-ÖØ-ÿ'\-]{2,})?)")]
    private static partial Regex LabeledFirstNameRegex();

    /// <summary>Regex matching combined <c>Patient: LAST, First</c>, <c>Patient: LAST^^First</c>, or <c>Patient: LAST First</c> lines.</summary>
    [GeneratedRegex(@"(?i)\b(?:patient|pat\.?\s*name|name|nom\s*/\s*pr[eé]nom)\s*[:=\-]\s*([A-Za-zÀ-ÖØ-öø-ÿ'\-]{2,})(?:\s*\^{1,3}\s*|\s*,\s*|\s+)([A-Za-zÀ-ÖØ-öø-ÿ'\-]{2,})")]
    private static partial Regex LabeledCombinedNameRegex();

    /// <summary>
    /// Regex matching DICOM <c>PN</c> caret-separated patient names burned into panoramic radiographs
    /// (e.g., <c>DUPONT^Jean</c>, <c>DUPONT^^Jean-Luc</c>, <c>DE LA TOUR^^JEAN</c>).
    /// </summary>
    [GeneratedRegex(@"\b([A-Za-zÀ-ÖØ-öø-ÿ][A-Za-zÀ-ÖØ-öø-ÿ'\-]{1,}(?:\s+[A-Za-zÀ-ÖØ-öø-ÿ'\-]{2,}){0,2})\s*\^{1,3}\s*([A-Za-zÀ-ÖØ-öø-ÿ][A-Za-zÀ-ÖØ-öø-ÿ'\-]{1,}(?:\s+[A-Za-zÀ-ÖØ-öø-ÿ'\-]{2,}){0,2})\b")]
    private static partial Regex DicomCaretNameRegex();

    /// <summary>
    /// Regex matching spaced carets or common OCR misreads (<c>^ ^</c>, <c>~ ~</c>, <c>" "</c>, <c>* *</c>, <c>°</c>, <c>¨</c>)
    /// between letter tokens so DICOM <c>NAME^^First</c> headers normalize cleanly before pattern matching.
    /// Intentionally excludes the ASCII apostrophe (<c>'</c>) to preserve names such as <c>O'Brien</c>.
    /// </summary>
    [GeneratedRegex(@"(?<=\p{L})\s*[\^~*""“”°¨]+(?:\s*[\^~*""“”°¨]+)*\s*(?=\p{L})")]
    private static partial Regex OcrNameSeparatorRegex();

    /// <summary>Regex matching honorific-prefixed names such as <c>M. DUPONT Jean</c> or <c>Mrs. SMITH Jane</c>.</summary>
    [GeneratedRegex(@"\b(?:M\.|Mr\.?|Mme\.?|Mlle\.?|Mrs\.?|Ms\.?|Dr\.?)\s+([A-Za-zÀ-ÖØ-öø-ÿ'\-]{2,})\s+([A-Za-zÀ-ÖØ-öø-ÿ'\-]{2,})")]
    private static partial Regex HonorificNameRegex();

    /// <summary>Regex matching classic radiology <c>FAMILYNAME, Firstname</c> or <c>FAMILYNAME Firstname</c> burn-ins.</summary>
    [GeneratedRegex(@"\b([A-ZÀ-ÖØ-Þ]{2,}(?:[\-'][A-ZÀ-ÖØ-Þ]{2,})?)(?:\s*,\s*|\s+)([A-ZÀ-ÖØ-Þ][a-zà-öø-ÿ]{1,}(?:[\-'][A-Za-zÀ-ÖØ-öø-ÿ]{2,})?)\b")]
    private static partial Regex UpperLastTitleFirstRegex();

    /// <summary>Regex matching PNG/JPEG text metadata keys likely to carry patient or author information.</summary>
    [GeneratedRegex(@"(?i)(?:patient|name|nom|prenom|dob|birth|id|ipp|mrn|comment|desc|author|title|subject|creator)")]
    private static partial Regex MetadataPhiKeyRegex();

    /// <summary>
    /// Regex matching metadata keys that specifically denote patient identity (excluding generic keys such as
    /// <c>Software</c>, <c>Comment</c>, or <c>Creator</c>, which are only flagged if their value contains PHI).
    /// </summary>
    [GeneratedRegex(@"(?i)(?:^|[:_\-\s])(?:patient(?:[\s_\-]*(?:name|id))?|nom(?:\s*de\s*famille)?|pr[eé]nom|surname|family[\s_\-]*name|first[\s_\-]*name|given[\s_\-]*name|dob|d\.?o\.?b\.?|birth(?:[\s_\-]*date)?|ddn|naissance|ipp|mrn|pid|pat\.?[\s_\-]*id)(?:$|[:_\-\s])")]
    private static partial Regex StrictPatientMetadataKeyRegex();

    /// <summary>Regex matching a plausible word (3+ letters containing at least one vowel/accented vowel).</summary>
    [GeneratedRegex(@"(?i)[A-Za-zÀ-ÖØ-öø-ÿ]*[AEIOUYÀÂÄÉÈÊËÎÏÔÖÙÛÜŸ][A-Za-zÀ-ÖØ-öø-ÿ]*")]
    private static partial Regex HasVowelRegex();

    /// <summary>Regex matching short clinical/radiology consonant acronyms and labels legitimately burned onto OPGs.</summary>
    [GeneratedRegex(@"(?i)\b(?:id|ipp|mrn|pid|dob|ddn|opg|pan|dr|mr|ms|mrs|mme|mlle|kv|kvp|ma|mas|dap|mgy|nom|pat|sex|age|date|ref|tel)\b")]
    private static partial Regex KnownClinicalTokenRegex();

    /// <summary>Regex matching a 4+ digit numeric identifier or year (e.g., <c>1984</c>, <c>482910</c>).</summary>
    [GeneratedRegex(@"\d{4,}")]
    private static partial Regex FourPlusDigitsRegex();

    /// <summary>
    /// Filters out OCR noise hallucinated from anatomical bone/vertebra/sinus gradients on clean
    /// panoramic radiographs while preserving legitimate burned-in patient headers and annotations.
    /// </summary>
    /// <param name="text">OCR-recognized candidate line text.</param>
    /// <param name="confidence">Tesseract confidence score in <c>0..100</c>.</param>
    /// <param name="boxWidth">Detected box width in native radiograph pixels.</param>
    /// <param name="boxHeight">Detected box height in native radiograph pixels.</param>
    /// <param name="imageWidth">Full radiograph width in pixels.</param>
    /// <param name="imageHeight">Full radiograph height in pixels.</param>
    /// <returns><c>true</c> when the detection is plausible burned-in text; <c>false</c> when likely radiograph noise.</returns>
    public static bool IsPlausibleBurnedInText(
        string? text,
        double confidence,
        double boxWidth,
        double boxHeight,
        int imageWidth,
        int imageHeight)
    {
        if (string.IsNullOrWhiteSpace(text) || imageWidth <= 0 || imageHeight <= 0)
        {
            return false;
        }

        // Step 1: Reject geometrically implausible boxes (real burned-in lines are compact, not huge bone blobs).
        if (boxWidth < 12 || boxHeight < 8)
        {
            return false;
        }

        var heightFraction = boxHeight / imageHeight;
        var widthFraction = boxWidth / imageWidth;
        if (heightFraction > 0.22)
        {
            return false;
        }

        var trimmed = NormalizeOcrSeparators(text.Trim());
        var nonSpaceChars = trimmed.Count(c => !char.IsWhiteSpace(c));
        var alnumChars = trimmed.Count(char.IsLetterOrDigit);
        if (nonSpaceChars == 0 || alnumChars < 3)
        {
            return false;
        }

        // Step 2: Reject punctuation/artifact soup (e.g., "| _ / . - '") and repeated-glyph noise ("lll", "ooo").
        var alnumRatio = (double)alnumChars / nonSpaceChars;
        if (alnumRatio < 0.60)
        {
            return false;
        }

        var distinctAlnum = trimmed.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).Distinct().Count();
        if (distinctAlnum < 2)
        {
            return false;
        }

        // Step 3: Structured clinical PHI lines (name/DOB/ID, including DICOM `NAME^^First` headers)
        // pass at >= 45% confidence because caret separators or large bold fonts can slightly lower OCR scores.
        if (ClassifyOcrLine(trimmed) == PhiRegionKind.PatientInfo)
        {
            return confidence >= 45;
        }

        // Reject excessively wide non-PHI boxes unless they contain dense multi-character text at high confidence.
        if (widthFraction > 0.55 && (alnumChars < 10 || confidence < 75))
        {
            return false;
        }

        // Step 4: Lines containing a 4+ digit number (e.g., IDs, years, `X:1243 Y:5464`) or a known
        // clinical token frequently score lower in LSTM OCR because they are not dictionary words.
        // The JS connected-component glyph filter already removes bone speckle, so accept them at >= 45%.
        if (FourPlusDigitsRegex().IsMatch(trimmed) || KnownClinicalTokenRegex().IsMatch(trimmed))
        {
            return confidence >= 45;
        }

        // Step 5: Generic burned-in overlay text requires stronger confidence (>= 65%) AND at least one
        // linguistically plausible word (3+ letters with a vowel).
        if (confidence < 65)
        {
            return false;
        }

        var words = trimmed.Split([' ', ',', ':', ';', '/', '\\', '|', '(', ')', '[', ']'], StringSplitOptions.RemoveEmptyEntries);
        foreach (var rawWord in words)
        {
            var lettersOnly = new string(rawWord.Where(char.IsLetter).ToArray());
            if (lettersOnly.Length >= 3 &&
                lettersOnly.Select(char.ToLowerInvariant).Distinct().Count() >= 2 &&
                HasVowelRegex().IsMatch(lettersOnly))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Extracts human-readable text metadata entries from PNG (<c>tEXt</c>/<c>iTXt</c>) or JPEG
    /// (<c>COM</c>/<c>APP1</c> XMP/EXIF ASCII strings) headers without external imaging libraries.
    /// </summary>
    /// <param name="imageBytes">Raw uploaded radiograph file bytes.</param>
    /// <returns>List of non-empty <c>"Key: Value"</c> metadata strings discovered in the file header.</returns>
    public static IReadOnlyList<string> ExtractEmbeddedTextMetadata(ReadOnlySpan<byte> imageBytes)
    {
        var results = new List<string>();
        if (imageBytes.Length < 16)
        {
            return results;
        }

        // Case 1: PNG signature (89 50 4E 47 0D 0A 1A 0A) — walk IHDR..IEND chunks for tEXt / iTXt.
        if (imageBytes[0] == 0x89 && imageBytes[1] == 0x50 && imageBytes[2] == 0x4E && imageBytes[3] == 0x47)
        {
            ExtractPngTextChunks(imageBytes, results);
            return results;
        }

        // Case 2: JPEG signature (FF D8) — inspect COM (FF FE) and APP1 (FF E1) segments before SOS (FF DA).
        if (imageBytes[0] == 0xFF && imageBytes[1] == 0xD8)
        {
            ExtractJpegTextSegments(imageBytes, results);
        }

        return results;
    }

    /// <summary>
    /// Parses OCR-recognized perimeter text lines and optional file metadata lines into temporary
    /// <see cref="EphemeralPatientInfo"/> fields (family name, first name, ISO DOB, and patient ID).
    /// </summary>
    /// <param name="ocrLines">Text lines recognized by offline Tesseract.js OCR.</param>
    /// <param name="metadataLines">Optional text entries extracted from PNG/JPEG file headers.</param>
    /// <param name="referenceYear">Optional current year used to distinguish birth dates from exam dates.</param>
    /// <returns>Populated <see cref="EphemeralPatientInfo"/> (fields remain <c>null</c> when not detected).</returns>
    public static EphemeralPatientInfo ParsePatientInfo(
        IEnumerable<string> ocrLines,
        IEnumerable<string>? metadataLines = null,
        int? referenceYear = null)
    {
        var currentYear = referenceYear ?? DateTime.UtcNow.Year;
        var allLines = new List<string>();

        if (ocrLines is not null)
        {
            allLines.AddRange(
                ocrLines
                    .Where(l => !string.IsNullOrWhiteSpace(l))
                    .Select(l => NormalizeOcrSeparators(l.Trim())));
        }

        if (metadataLines is not null)
        {
            allLines.AddRange(
                metadataLines
                    .Where(l => !string.IsNullOrWhiteSpace(l))
                    .Select(l => NormalizeOcrSeparators(l.Trim())));
        }

        if (allLines.Count == 0)
        {
            return EphemeralPatientInfo.Empty;
        }

        string? familyName = null;
        string? firstName = null;
        string? dob = null;
        string? patientId = null;

        // Pass 1: High-confidence explicitly labeled fields (NOM, PRENOM, Patient:, DOB, Né(e) le, ID/IPP).
        foreach (var line in allLines)
        {
            if (patientId is null)
            {
                var idMatch = PatientIdRegex().Match(line);
                if (idMatch.Success)
                {
                    var candidate = idMatch.Groups[1].Value.Trim();
                    if (candidate.Any(char.IsDigit))
                    {
                        patientId = candidate;
                    }
                }
            }

            if (dob is null)
            {
                var dobMatch = LabeledDobRegex().Match(line);
                if (dobMatch.Success)
                {
                    dob = TryNormalizeIsoDate(dobMatch.Groups[1].Value, currentYear, allowCurrentYear: false);
                }
            }

            if (familyName is null)
            {
                var famMatch = LabeledFamilyNameRegex().Match(line);
                if (famMatch.Success && !IsTechnicalText(famMatch.Groups[1].Value))
                {
                    familyName = CleanNameToken(famMatch.Groups[1].Value);
                }
            }

            if (firstName is null)
            {
                var firstMatch = LabeledFirstNameRegex().Match(line);
                if (firstMatch.Success && !IsTechnicalText(firstMatch.Groups[1].Value))
                {
                    firstName = CleanNameToken(firstMatch.Groups[1].Value);
                }
            }

            if (familyName is null && firstName is null)
            {
                var combinedMatch = LabeledCombinedNameRegex().Match(line);
                if (combinedMatch.Success &&
                    !IsTechnicalText(combinedMatch.Groups[1].Value) &&
                    !IsTechnicalText(combinedMatch.Groups[2].Value))
                {
                    familyName = CleanNameToken(combinedMatch.Groups[1].Value);
                    firstName = CleanNameToken(combinedMatch.Groups[2].Value);
                }
            }

            if (familyName is null && firstName is null)
            {
                var caretMatch = DicomCaretNameRegex().Match(line);
                if (caretMatch.Success &&
                    !IsTechnicalText(caretMatch.Groups[1].Value) &&
                    !IsTechnicalText(caretMatch.Groups[2].Value))
                {
                    familyName = CleanNameToken(caretMatch.Groups[1].Value);
                    firstName = CleanNameToken(caretMatch.Groups[2].Value);
                }
            }
        }

        // Pass 2: Unlabeled clinical header heuristics (honorifics, `LASTNAME Firstname`, and birth dates).
        foreach (var line in allLines)
        {
            if (IsTechnicalText(line))
            {
                continue;
            }

            if (familyName is null && firstName is null)
            {
                var honMatch = HonorificNameRegex().Match(line);
                if (honMatch.Success &&
                    !IsTechnicalText(honMatch.Groups[1].Value) &&
                    !IsTechnicalText(honMatch.Groups[2].Value))
                {
                    familyName = CleanNameToken(honMatch.Groups[1].Value);
                    firstName = CleanNameToken(honMatch.Groups[2].Value);
                }
            }

            if (familyName is null && firstName is null)
            {
                var upperMatch = UpperLastTitleFirstRegex().Match(line);
                if (upperMatch.Success &&
                    !IsTechnicalText(upperMatch.Groups[1].Value) &&
                    !IsTechnicalText(upperMatch.Groups[2].Value))
                {
                    familyName = CleanNameToken(upperMatch.Groups[1].Value);
                    firstName = CleanNameToken(upperMatch.Groups[2].Value);
                }
            }

            if (dob is null && !ExamDateContextRegex().IsMatch(line))
            {
                foreach (Match dateMatch in AnyDateRegex().Matches(line))
                {
                    var normalized = TryNormalizeIsoDate(dateMatch.Groups[1].Value, currentYear, allowCurrentYear: false);
                    if (normalized is not null)
                    {
                        dob = normalized;
                        break;
                    }
                }
            }
        }

        return new EphemeralPatientInfo(familyName, firstName, dob, patientId);
    }

    /// <summary>
    /// Classifies whether an OCR-recognized text line likely contains patient-identifying PHI
    /// (name, DOB, or patient ID) versus generic burned-in overlay text.
    /// </summary>
    /// <param name="text">OCR line text.</param>
    /// <returns><see cref="PhiRegionKind.PatientInfo"/> when PHI patterns match; otherwise <see cref="PhiRegionKind.OverlayText"/>.</returns>
    public static PhiRegionKind ClassifyOcrLine(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return PhiRegionKind.OverlayText;
        }

        var trimmed = NormalizeOcrSeparators(text.Trim());
        if (PatientIdRegex().IsMatch(trimmed) ||
            LabeledDobRegex().IsMatch(trimmed) ||
            LabeledFamilyNameRegex().IsMatch(trimmed) ||
            LabeledFirstNameRegex().IsMatch(trimmed) ||
            LabeledCombinedNameRegex().IsMatch(trimmed) ||
            HonorificNameRegex().IsMatch(trimmed))
        {
            return PhiRegionKind.PatientInfo;
        }

        var caretMatch = DicomCaretNameRegex().Match(trimmed);
        if (caretMatch.Success &&
            !IsTechnicalText(caretMatch.Groups[1].Value) &&
            !IsTechnicalText(caretMatch.Groups[2].Value))
        {
            return PhiRegionKind.PatientInfo;
        }

        if (!IsTechnicalText(trimmed) &&
            (UpperLastTitleFirstRegex().IsMatch(trimmed) ||
             (!ExamDateContextRegex().IsMatch(trimmed) && AnyDateRegex().IsMatch(trimmed))))
        {
            return PhiRegionKind.PatientInfo;
        }

        return PhiRegionKind.OverlayText;
    }

    /// <summary>
    /// Computes safe outer-margin <see cref="CropBounds"/> that exclude all selected perimeter boxes
    /// without cutting into the central dental arch. Returns <c>null</c> if any selected box sits too
    /// deep inside the radiograph or if cropping would remove more than the safe margin thresholds.
    /// </summary>
    /// <param name="imageWidth">Native radiograph width in pixels.</param>
    /// <param name="imageHeight">Native radiograph height in pixels.</param>
    /// <param name="regions">All detected/manual regions (only those with <see cref="PhiRegionBox.IsSelected"/> are considered).</param>
    /// <returns>Safe <see cref="CropBounds"/> when margin cropping is viable; otherwise <c>null</c>.</returns>
    public static CropBounds? ComputeSuggestedMarginCrop(
        int imageWidth,
        int imageHeight,
        IReadOnlyList<PhiRegionBox> regions)
    {
        if (imageWidth < 200 || imageHeight < 100 || regions is null)
        {
            return null;
        }

        var selected = regions.Where(r => r.IsSelected).ToList();
        if (selected.Count == 0)
        {
            return null;
        }

        var maxTopCut = (int)Math.Floor(imageHeight * MaxSafeVerticalCropFraction);
        var maxBottomCut = (int)Math.Floor(imageHeight * MaxSafeVerticalCropFraction);
        var maxLeftCut = (int)Math.Floor(imageWidth * MaxSafeHorizontalCropFraction);
        var maxRightCut = (int)Math.Floor(imageWidth * MaxSafeHorizontalCropFraction);

        int cropTop = 0;
        int cropBottom = imageHeight;
        int cropLeft = 0;
        int cropRight = imageWidth;

        foreach (var box in selected)
        {
            var x1 = Math.Clamp((int)Math.Floor(Math.Min(box.X1, box.X2)), 0, imageWidth);
            var y1 = Math.Clamp((int)Math.Floor(Math.Min(box.Y1, box.Y2)), 0, imageHeight);
            var x2 = Math.Clamp((int)Math.Ceiling(Math.Max(box.X1, box.X2)), 0, imageWidth);
            var y2 = Math.Clamp((int)Math.Ceiling(Math.Max(box.Y1, box.Y2)), 0, imageHeight);

            var fitsTopBand = y2 + CropSafetyPaddingPx <= maxTopCut;
            var fitsBottomBand = (imageHeight - y1) + CropSafetyPaddingPx <= maxBottomCut;
            var fitsLeftBand = x2 + CropSafetyPaddingPx <= maxLeftCut;
            var fitsRightBand = (imageWidth - x1) + CropSafetyPaddingPx <= maxRightCut;

            if (fitsTopBand)
            {
                cropTop = Math.Max(cropTop, y2 + CropSafetyPaddingPx);
            }
            else if (fitsBottomBand)
            {
                cropBottom = Math.Min(cropBottom, y1 - CropSafetyPaddingPx);
            }
            else if (fitsLeftBand)
            {
                cropLeft = Math.Max(cropLeft, x2 + CropSafetyPaddingPx);
            }
            else if (fitsRightBand)
            {
                cropRight = Math.Min(cropRight, x1 - CropSafetyPaddingPx);
            }
            else
            {
                // At least one selected box lies inside the anatomical core -> recommend black-box redaction instead.
                return null;
            }
        }

        if (cropRight - cropLeft < imageWidth * 0.65 || cropBottom - cropTop < imageHeight * 0.55)
        {
            return null;
        }

        if (cropLeft == 0 && cropTop == 0 && cropRight == imageWidth && cropBottom == imageHeight)
        {
            return null;
        }

        return new CropBounds(cropLeft, cropTop, cropRight, cropBottom);
    }

    /// <summary>
    /// Determines whether an extracted PNG/JPEG metadata line (<c>"Key: Value"</c>) is coherent with
    /// patient identification data rather than benign software/encoder metadata (such as <c>Software: GIMP</c>).
    /// </summary>
    /// <param name="entry">Metadata entry formatted as <c>"Key: Value"</c> or free text.</param>
    /// <returns><c>true</c> when the entry contains patient-identifying text or uses an explicit patient-identity key.</returns>
    public static bool IsPatientIdentifyingMetadata(string? entry)
    {
        if (string.IsNullOrWhiteSpace(entry))
        {
            return false;
        }

        var trimmed = entry.Trim();

        // Step 1: Flag any metadata entry whose full text classifies as patient info or parses a patient field.
        if (ClassifyOcrLine(trimmed) == PhiRegionKind.PatientInfo)
        {
            return true;
        }

        if (ParsePatientInfo([], [trimmed]).HasAnyField)
        {
            return true;
        }

        // Step 2: Also flag entries with an explicit patient-identity key (e.g., `PatientName: ...`) and non-technical value.
        var colonIndex = trimmed.IndexOf(':', StringComparison.Ordinal);
        if (colonIndex > 0 && colonIndex < trimmed.Length - 1)
        {
            var key = trimmed[..colonIndex].Trim();
            var value = trimmed[(colonIndex + 1)..].Trim();
            if (!string.IsNullOrWhiteSpace(value) &&
                !IsTechnicalText(value) &&
                StrictPatientMetadataKeyRegex().IsMatch(key))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Returns <c>true</c> when a detected region's bounding box is oriented horizontally
    /// (<c>width &gt;= height</c>), distinguishing horizontal text lines (which may contain
    /// patient-identifying information) from vertical side-margin manufacturer labels (<c>height &gt; width</c>).
    /// </summary>
    /// <param name="box">Detected or manual region box in native radiograph pixel coordinates.</param>
    /// <returns><c>true</c> when horizontal or square; <c>false</c> when vertically oriented.</returns>
    public static bool IsHorizontalRegion(PhiRegionBox box) =>
        Math.Abs(box.X2 - box.X1) >= Math.Abs(box.Y2 - box.Y1);

    /// <summary>
    /// Evaluates the currently remaining OCR regions and embedded file metadata entries to determine
    /// whether any unresolved text that could identify a patient remains on the active radiograph:
    /// any <see cref="PhiRegionKind.PatientInfo"/> region, any horizontally oriented OCR text region
    /// (<see cref="IsHorizontalRegion"/>), or any patient-identifying file metadata entry.
    /// Vertically oriented side-margin overlays (such as manufacturer names) and benign encoder
    /// metadata do not trigger an unresolved patient-data warning.
    /// </summary>
    /// <param name="regions">Remaining OCR/manual regions tracked on the radiograph.</param>
    /// <param name="metadataEntries">Remaining embedded PNG/JPEG text metadata entries.</param>
    /// <returns>An <see cref="UnresolvedPhiSummary"/> listing unresolved regions and metadata.</returns>
    public static UnresolvedPhiSummary EvaluateUnresolvedPhi(
        IReadOnlyList<PhiRegionBox>? regions,
        IReadOnlyList<string>? metadataEntries)
    {
        // Step 1: Flag all non-manual PatientInfo regions and any horizontal OCR text (vertical side labels excluded).
        var unresolvedRegions = regions is { Count: > 0 }
            ? regions.Where(r => !r.IsManual && (r.Kind == PhiRegionKind.PatientInfo || IsHorizontalRegion(r))).ToList()
            : [];

        // Step 2: Keep only file metadata lines coherent with patient identification data.
        var unresolvedMetadata = metadataEntries is { Count: > 0 }
            ? metadataEntries.Where(IsPatientIdentifyingMetadata).ToList()
            : [];

        return unresolvedRegions.Count == 0 && unresolvedMetadata.Count == 0
            ? UnresolvedPhiSummary.None
            : new UnresolvedPhiSummary(unresolvedRegions, unresolvedMetadata);
    }

    /// <summary>
    /// Computes which previously detected OCR regions remain visible and uncovered on the radiograph
    /// after applying black-box redactions and/or an outer-margin crop. Regions covered by applied
    /// redaction boxes (by matching ID or &gt;= 85% area coverage) or trimmed away by the crop are removed;
    /// surviving regions are translated into post-crop pixel coordinates when cropping occurred.
    /// </summary>
    /// <param name="existingRegions">Detected regions present before the apply operation.</param>
    /// <param name="mode">Removal mode that was applied.</param>
    /// <param name="appliedBoxes">Redaction rectangles painted solid black in pre-crop pixel coordinates.</param>
    /// <param name="cropBounds">Crop rectangle kept when <paramref name="mode"/> is <see cref="DeidentificationMode.CropMargins"/>; otherwise <c>null</c>.</param>
    /// <returns>Remaining uncovered regions (pre-selected for follow-up review if any survive).</returns>
    public static IReadOnlyList<PhiRegionBox> ComputeRemainingRegionsAfterApply(
        IReadOnlyList<PhiRegionBox>? existingRegions,
        DeidentificationMode mode,
        IReadOnlyList<PhiRegionBox>? appliedBoxes,
        CropBounds? cropBounds)
    {
        if (existingRegions is null || existingRegions.Count == 0)
        {
            return [];
        }

        var applied = appliedBoxes ?? [];
        var appliedIds = new HashSet<string>(
            applied.Where(b => !string.IsNullOrWhiteSpace(b.Id)).Select(b => b.Id),
            StringComparer.Ordinal);
        var activeCrop = mode == DeidentificationMode.CropMargins ? cropBounds : null;
        var remaining = new List<PhiRegionBox>();

        foreach (var region in existingRegions)
        {
            // Step 1: Ignore transient manual boxes; only track original detected OCR regions.
            if (region.IsManual)
            {
                continue;
            }

            // Step 2: Check whether this region was directly selected or geometrically covered by applied black boxes.
            if ((!string.IsNullOrWhiteSpace(region.Id) && appliedIds.Contains(region.Id)) ||
                IsRegionCoveredByBoxes(region, applied))
            {
                continue;
            }

            var rx1 = Math.Min(region.X1, region.X2);
            var ry1 = Math.Min(region.Y1, region.Y2);
            var rx2 = Math.Max(region.X1, region.X2);
            var ry2 = Math.Max(region.Y1, region.Y2);
            var regionArea = Math.Max(1.0, (rx2 - rx1) * (ry2 - ry1));

            // Step 3: If an outer-margin crop was applied, drop regions trimmed off and rebase survivors.
            if (activeCrop is not null)
            {
                var ix1 = Math.Max(rx1, activeCrop.Left);
                var iy1 = Math.Max(ry1, activeCrop.Top);
                var ix2 = Math.Min(rx2, activeCrop.Right);
                var iy2 = Math.Min(ry2, activeCrop.Bottom);

                if (ix2 <= ix1 || iy2 <= iy1)
                {
                    continue;
                }

                var visibleFraction = ((ix2 - ix1) * (iy2 - iy1)) / regionArea;
                if (1.0 - visibleFraction >= MinRedactionCoverageFraction)
                {
                    continue;
                }

                remaining.Add(region with
                {
                    X1 = Math.Round(ix1 - activeCrop.Left, 1),
                    Y1 = Math.Round(iy1 - activeCrop.Top, 1),
                    X2 = Math.Round(ix2 - activeCrop.Left, 1),
                    Y2 = Math.Round(iy2 - activeCrop.Top, 1),
                    IsSelected = true
                });
                continue;
            }

            remaining.Add(region with { IsSelected = true });
        }

        return remaining;
    }

    /// <summary>
    /// Checks whether one or more applied redaction rectangles cover at least
    /// <see cref="MinRedactionCoverageFraction"/> (85%) of <paramref name="region"/>'s area.
    /// </summary>
    private static bool IsRegionCoveredByBoxes(PhiRegionBox region, IReadOnlyList<PhiRegionBox> appliedBoxes)
    {
        if (appliedBoxes.Count == 0)
        {
            return false;
        }

        var rx1 = Math.Min(region.X1, region.X2);
        var ry1 = Math.Min(region.Y1, region.Y2);
        var rx2 = Math.Max(region.X1, region.X2);
        var ry2 = Math.Max(region.Y1, region.Y2);
        var rw = rx2 - rx1;
        var rh = ry2 - ry1;
        var area = rw * rh;
        if (area <= 0)
        {
            return true;
        }

        // Fast path: check single-box area overlap and collect boxes intersecting this region.
        var intersecting = new List<(double X1, double Y1, double X2, double Y2)>();
        foreach (var box in appliedBoxes)
        {
            var bx1 = Math.Min(box.X1, box.X2);
            var by1 = Math.Min(box.Y1, box.Y2);
            var bx2 = Math.Max(box.X1, box.X2);
            var by2 = Math.Max(box.Y1, box.Y2);

            var ix1 = Math.Max(rx1, bx1);
            var iy1 = Math.Max(ry1, by1);
            var ix2 = Math.Min(rx2, bx2);
            var iy2 = Math.Min(ry2, by2);

            if (ix2 <= ix1 || iy2 <= iy1)
            {
                continue;
            }

            var overlap = (ix2 - ix1) * (iy2 - iy1);
            if (overlap / area >= MinRedactionCoverageFraction)
            {
                return true;
            }

            intersecting.Add((bx1, by1, bx2, by2));
        }

        if (intersecting.Count < 2)
        {
            return false;
        }

        // Multi-box union path: evaluate an 8x8 uniform cell-center grid inside the region.
        const int GridSteps = 8;
        var coveredCells = 0;
        const int TotalCells = GridSteps * GridSteps;
        for (var gx = 0; gx < GridSteps; gx++)
        {
            var px = rx1 + ((gx + 0.5) / GridSteps) * rw;
            for (var gy = 0; gy < GridSteps; gy++)
            {
                var py = ry1 + ((gy + 0.5) / GridSteps) * rh;
                for (var b = 0; b < intersecting.Count; b++)
                {
                    var box = intersecting[b];
                    if (px >= box.X1 && px <= box.X2 && py >= box.Y1 && py <= box.Y2)
                    {
                        coveredCells++;
                        break;
                    }
                }
            }
        }

        return (double)coveredCells / TotalCells >= MinRedactionCoverageFraction;
    }

    /// <summary>
    /// Normalizes spaced DICOM caret separators and common OCR look-alikes between letters
    /// (e.g., <c>DERBANNE^ ^Mathieu</c>, <c>DERBANNE~ ~Mathieu</c>) into canonical <c>^^</c>.
    /// </summary>
    /// <param name="text">Raw OCR or metadata text line.</param>
    /// <returns>Normalized text with OCR separator artifacts collapsed to <c>^^</c>.</returns>
    internal static string NormalizeOcrSeparators(string text) =>
        string.IsNullOrEmpty(text) ? text : OcrNameSeparatorRegex().Replace(text, "^^");

    /// <summary>
    /// Propagates <see cref="PhiRegionKind.PatientInfo"/> classification transitively across
    /// stacked header blocks: any non-manual, non-technical <see cref="PhiRegionKind.OverlayText"/>
    /// line with at least 3 alphanumeric characters that sits directly above or below (and horizontally
    /// aligned with) a confirmed <see cref="PhiRegionKind.PatientInfo"/> line is upgraded to
    /// <see cref="PhiRegionKind.PatientInfo"/> so garbled adjacent name or coordinate lines stay flagged.
    /// </summary>
    /// <param name="regions">Detected OCR/manual regions (not mutated).</param>
    /// <returns>New list containing regions with header-block propagation applied.</returns>
    public static IReadOnlyList<PhiRegionBox> PropagatePatientInfoToHeaderBlock(
        IReadOnlyList<PhiRegionBox> regions)
    {
        if (regions is null || regions.Count == 0)
        {
            return [];
        }

        var result = regions.ToList();
        var changed = true;

        while (changed)
        {
            changed = false;
            for (var i = 0; i < result.Count; i++)
            {
                var candidate = result[i];
                if (candidate.IsManual ||
                    candidate.Kind != PhiRegionKind.OverlayText ||
                    string.IsNullOrWhiteSpace(candidate.Text) ||
                    IsTechnicalText(candidate.Text) ||
                    candidate.Text.Count(char.IsLetterOrDigit) < 3)
                {
                    continue;
                }

                for (var j = 0; j < result.Count; j++)
                {
                    if (i == j || result[j].Kind != PhiRegionKind.PatientInfo)
                    {
                        continue;
                    }

                    if (AreVerticallyAdjacentHeaderLines(candidate, result[j]))
                    {
                        result[i] = candidate with { Kind = PhiRegionKind.PatientInfo };
                        changed = true;
                        break;
                    }
                }
            }
        }

        return result;
    }

    /// <summary>
    /// Returns <c>true</c> when two OCR line boxes are vertically stacked and left-aligned or
    /// horizontally overlapping enough to belong to the same burned-in radiograph header block.
    /// </summary>
    private static bool AreVerticallyAdjacentHeaderLines(PhiRegionBox a, PhiRegionBox b)
    {
        var ax1 = Math.Min(a.X1, a.X2);
        var ay1 = Math.Min(a.Y1, a.Y2);
        var ax2 = Math.Max(a.X1, a.X2);
        var ay2 = Math.Max(a.Y1, a.Y2);

        var bx1 = Math.Min(b.X1, b.X2);
        var by1 = Math.Min(b.Y1, b.Y2);
        var bx2 = Math.Max(b.X1, b.X2);
        var by2 = Math.Max(b.Y1, b.Y2);

        var h = Math.Min(Math.Max(1.0, ay2 - ay1), Math.Max(1.0, by2 - by1));
        var vGap = Math.Max(0.0, Math.Max(ay1, by1) - Math.Min(ay2, by2));
        if (vGap > 1.2 * h)
        {
            return false;
        }

        var leftAligned = Math.Abs(ax1 - bx1) <= 1.5 * h;
        var minW = Math.Min(Math.Max(1.0, ax2 - ax1), Math.Max(1.0, bx2 - bx1));
        var hOverlap = Math.Max(0.0, Math.Min(ax2, bx2) - Math.Max(ax1, bx1));
        var overlapsEnough = hOverlap >= 0.30 * minW;

        return leftAligned || overlapsEnough;
    }

    /// <summary>
    /// Generates a neutral, anonymized PNG filename for exporting a de-identified radiograph for AI
    /// training, intentionally omitting the original filename in case it contained the patient's name.
    /// </summary>
    /// <param name="deidentifiedImageHash">SHA-256 hex digest of the de-identified PNG bytes.</param>
    /// <returns>Safe neutral filename such as <c>"opg_deidentified_a1b2c3d4.png"</c>.</returns>
    public static string BuildDeidentifiedFileName(string? deidentifiedImageHash)
    {
        var shortHash = !string.IsNullOrWhiteSpace(deidentifiedImageHash) && deidentifiedImageHash.Length >= 8
            ? deidentifiedImageHash[..8].ToLowerInvariant()
            : DateTime.UtcNow.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);

        return $"opg_deidentified_{shortHash}.png";
    }

    /// <summary>
    /// Normalizes a raw date string (<c>YYYY-MM-DD</c>, <c>DD/MM/YYYY</c>, <c>DD.MM.YYYY</c>, etc.)
    /// into canonical ISO <c>yyyy-MM-dd</c> format when representing a plausible birth date.
    /// </summary>
    private static string? TryNormalizeIsoDate(string rawDate, int currentYear, bool allowCurrentYear)
    {
        var cleaned = rawDate.Trim().Replace('.', '/').Replace('-', '/');
        var parts = cleaned.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 3 ||
            !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var p0) ||
            !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var p1) ||
            !int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out var p2))
        {
            return null;
        }

        int year, month, day;
        if (parts[0].Length == 4)
        {
            // ISO order: YYYY/MM/DD
            year = p0;
            month = p1;
            day = p2;
        }
        else
        {
            // Expand 2-digit years carefully (e.g. 84 -> 1984, 15 -> 2015).
            year = parts[2].Length == 2
                ? (p2 <= (currentYear % 100) ? 2000 + p2 : 1900 + p2)
                : p2;

            // Default to European DD/MM/YYYY (standard in French/EU clinics), falling back to MM/DD/YYYY if p1 > 12.
            if (p1 > 12 && p0 <= 12)
            {
                month = p0;
                day = p1;
            }
            else
            {
                day = p0;
                month = p1;
            }
        }

        var maxYear = allowCurrentYear ? currentYear : currentYear - 1;
        if (year < 1900 || year > maxYear || month is < 1 or > 12 || day is < 1 or > 31)
        {
            return null;
        }

        try
        {
            var dt = new DateOnly(year, month, day);
            return dt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    /// <summary>Returns <c>true</c> if <paramref name="text"/> looks like technical X-ray exposure metadata.</summary>
    private static bool IsTechnicalText(string text) => TechnicalTextRegex().IsMatch(text);

    /// <summary>Trims punctuation artifacts from an OCR-extracted name token.</summary>
    private static string? CleanNameToken(string raw)
    {
        var trimmed = raw.Trim().Trim(',', '.', ':', ';', '-', '_');
        return trimmed.Length >= 2 ? trimmed : null;
    }

    /// <summary>Scans PNG chunks for uncompressed <c>tEXt</c> and <c>iTXt</c> metadata entries.</summary>
    private static void ExtractPngTextChunks(ReadOnlySpan<byte> data, List<string> results)
    {
        int offset = 8; // Skip 8-byte PNG signature.
        while (offset + 12 <= data.Length)
        {
            var length = BinaryPrimitives.ReadUInt32BigEndian(data.Slice(offset, 4));
            var chunkType = Encoding.ASCII.GetString(data.Slice(offset + 4, 4));
            var payloadOffset = offset + 8;

            if (length > (uint)(data.Length - payloadOffset - 4))
            {
                break;
            }

            if (chunkType is "tEXt" or "iTXt" && length > 0 && length <= 65_536)
            {
                var chunkSpan = data.Slice(payloadOffset, (int)length);
                var nulIndex = chunkSpan.IndexOf((byte)0);
                if (nulIndex > 0 && nulIndex < chunkSpan.Length - 1)
                {
                    var key = Encoding.Latin1.GetString(chunkSpan[..nulIndex]).Trim();
                    string value;
                    if (chunkType == "tEXt")
                    {
                        value = Encoding.Latin1.GetString(chunkSpan[(nulIndex + 1)..]).Trim();
                    }
                    else
                    {
                        // iTXt layout: keyword\0 compressionFlag compressionMethod langTag\0 translatedKeyword\0 text
                        var rest = chunkSpan[(nulIndex + 1)..];
                        if (rest.Length >= 4 && rest[0] == 0)
                        {
                            var afterFlags = rest[2..];
                            var langNul = afterFlags.IndexOf((byte)0);
                            if (langNul >= 0 && langNul + 1 < afterFlags.Length)
                            {
                                var afterLang = afterFlags[(langNul + 1)..];
                                var transNul = afterLang.IndexOf((byte)0);
                                value = transNul >= 0 && transNul + 1 < afterLang.Length
                                    ? Encoding.UTF8.GetString(afterLang[(transNul + 1)..]).Trim()
                                    : string.Empty;
                            }
                            else
                            {
                                value = string.Empty;
                            }
                        }
                        else
                        {
                            value = string.Empty;
                        }
                    }

                    if (!string.IsNullOrWhiteSpace(key) && !string.IsNullOrWhiteSpace(value))
                    {
                        results.Add($"{key}: {value}");
                    }
                }
            }

            if (chunkType == "IEND")
            {
                break;
            }

            offset = payloadOffset + (int)length + 4;
        }
    }

    /// <summary>Scans JPEG header segments (<c>COM</c> and <c>APP1</c>) for embedded comment or XMP text.</summary>
    private static void ExtractJpegTextSegments(ReadOnlySpan<byte> data, List<string> results)
    {
        int offset = 2; // Skip FF D8 SOI marker.
        while (offset + 4 <= data.Length)
        {
            if (data[offset] != 0xFF)
            {
                break;
            }

            var marker = data[offset + 1];
            // Stop at Start of Scan (DA) or End of Image (D9).
            if (marker is 0xDA or 0xD9)
            {
                break;
            }

            // Standalone markers without length field.
            if (marker is 0x01 or (>= 0xD0 and <= 0xD7))
            {
                offset += 2;
                continue;
            }

            var segLen = BinaryPrimitives.ReadUInt16BigEndian(data.Slice(offset + 2, 2));
            if (segLen < 2 || offset + 2 + segLen > data.Length)
            {
                break;
            }

            var payload = data.Slice(offset + 4, segLen - 2);
            if (marker == 0xFE && payload.Length > 0 && payload.Length <= 16_384)
            {
                // JPEG COM comment segment.
                var comment = Encoding.UTF8.GetString(payload).Trim('\0', ' ', '\r', '\n');
                if (!string.IsNullOrWhiteSpace(comment))
                {
                    results.Add($"Comment: {comment}");
                }
            }
            else if (marker == 0xE1 && payload.Length > 32 && payload.Length <= 65_536)
            {
                // XMP XML packet inside APP1 (`http://ns.adobe.com/xap/1.0/\0`).
                var text = Encoding.UTF8.GetString(payload);
                if (text.Contains("xmpmeta", StringComparison.OrdinalIgnoreCase) &&
                    MetadataPhiKeyRegex().IsMatch(text))
                {
                    // Extract concise XML tag values that look like patient/description metadata.
                    foreach (Match m in Regex.Matches(text, @"<([a-zA-Z0-9:_-]{2,40})>([^<]{2,120})</\1>"))
                    {
                        var tag = m.Groups[1].Value;
                        var val = m.Groups[2].Value.Trim();
                        if (MetadataPhiKeyRegex().IsMatch(tag) && !string.IsNullOrWhiteSpace(val))
                        {
                            results.Add($"{tag}: {val}");
                        }
                    }
                }
            }

            offset += 2 + segLen;
        }
    }
}
