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

    /// <summary>Regex matching combined <c>Patient: LAST, First</c> or <c>Patient: LAST First</c> lines.</summary>
    [GeneratedRegex(@"(?i)\b(?:patient|pat\.?\s*name|name|nom\s*/\s*pr[eé]nom)\s*[:=\-]\s*([A-Za-zÀ-ÖØ-öø-ÿ'\-]{2,})(?:\s*,\s*|\s+)([A-Za-zÀ-ÖØ-öø-ÿ'\-]{2,})")]
    private static partial Regex LabeledCombinedNameRegex();

    /// <summary>Regex matching honorific-prefixed names such as <c>M. DUPONT Jean</c> or <c>Mrs. SMITH Jane</c>.</summary>
    [GeneratedRegex(@"\b(?:M\.|Mr\.?|Mme\.?|Mlle\.?|Mrs\.?|Ms\.?|Dr\.?)\s+([A-Za-zÀ-ÖØ-öø-ÿ'\-]{2,})\s+([A-Za-zÀ-ÖØ-öø-ÿ'\-]{2,})")]
    private static partial Regex HonorificNameRegex();

    /// <summary>Regex matching classic radiology <c>FAMILYNAME, Firstname</c> or <c>FAMILYNAME Firstname</c> burn-ins.</summary>
    [GeneratedRegex(@"\b([A-ZÀ-ÖØ-Þ]{2,}(?:[\-'][A-ZÀ-ÖØ-Þ]{2,})?)(?:\s*,\s*|\s+)([A-ZÀ-ÖØ-Þ][a-zà-öø-ÿ]{1,}(?:[\-'][A-Za-zÀ-ÖØ-öø-ÿ]{2,})?)\b")]
    private static partial Regex UpperLastTitleFirstRegex();

    /// <summary>Regex matching PNG/JPEG text metadata keys likely to carry patient or author information.</summary>
    [GeneratedRegex(@"(?i)(?:patient|name|nom|prenom|dob|birth|id|ipp|mrn|comment|desc|author|title|subject|creator)")]
    private static partial Regex MetadataPhiKeyRegex();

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
        if (heightFraction > 0.10)
        {
            return false;
        }

        var trimmed = text.Trim();
        var nonSpaceChars = trimmed.Count(c => !char.IsWhiteSpace(c));
        var alnumChars = trimmed.Count(char.IsLetterOrDigit);
        if (nonSpaceChars == 0 || alnumChars < 3)
        {
            return false;
        }

        // Reject excessively wide boxes unless they contain dense multi-character text at high confidence.
        if (widthFraction > 0.55 && (alnumChars < 10 || confidence < 75))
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

        // Step 3: Structured clinical PHI lines (name/DOB/ID) pass at >= 58% confidence.
        if (ClassifyOcrLine(trimmed) == PhiRegionKind.PatientInfo)
        {
            return confidence >= 58;
        }

        // Step 4: Generic burned-in overlay text requires stronger confidence (>= 68%) AND at least one
        // linguistically plausible word (3+ letters with a vowel), a known clinical token, or a 4+ digit number.
        if (confidence < 68)
        {
            return false;
        }

        if (FourPlusDigitsRegex().IsMatch(trimmed) || KnownClinicalTokenRegex().IsMatch(trimmed))
        {
            return true;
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
            allLines.AddRange(ocrLines.Where(l => !string.IsNullOrWhiteSpace(l)).Select(l => l.Trim()));
        }

        if (metadataLines is not null)
        {
            allLines.AddRange(metadataLines.Where(l => !string.IsNullOrWhiteSpace(l)).Select(l => l.Trim()));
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

        var trimmed = text.Trim();
        if (PatientIdRegex().IsMatch(trimmed) ||
            LabeledDobRegex().IsMatch(trimmed) ||
            LabeledFamilyNameRegex().IsMatch(trimmed) ||
            LabeledFirstNameRegex().IsMatch(trimmed) ||
            LabeledCombinedNameRegex().IsMatch(trimmed) ||
            HonorificNameRegex().IsMatch(trimmed))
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
