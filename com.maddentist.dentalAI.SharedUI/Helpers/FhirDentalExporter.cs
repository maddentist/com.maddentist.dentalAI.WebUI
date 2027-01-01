using System.Globalization;
using System.Security;
using System.Text.Json;
using com.maddentist.dentalAI.SharedUI.Models;

namespace com.maddentist.dentalAI.SharedUI.Helpers;

/// <summary>
/// Options controlling which optional clinical/spatial details are serialized into an
/// exported HL7 FHIR R4 odontogram <c>Bundle</c>.
/// </summary>
/// <param name="IncludeGeometry">When <c>true</c>, includes native pixel bounding boxes and 2D contour polygons.</param>
/// <param name="IncludeAbsentTeeth">When <c>true</c>, includes <c>Observation</c> entries for absent/missing teeth.</param>
public sealed record FhirExportOptions(
    bool IncludeGeometry = true,
    bool IncludeAbsentTeeth = true);

/// <summary>
/// Input snapshot passed to <see cref="FhirDentalExporter.BuildBundleJson"/> representing a completed
/// DentalAI panoramic radiograph analysis (with optional clinician edits).
/// </summary>
/// <param name="Teeth">Consolidated 32-tooth FDI chart produced by inference and/or Editor Mode.</param>
/// <param name="AppVersion">Running DentalAI <c>xx.yy.zzzz</c> version metadata for <c>Device</c> provenance.</param>
/// <param name="RadiographFileName">Optional display filename of the analyzed radiograph (no personal PII).</param>
/// <param name="ImageHash">Optional SHA-256 hex digest identifying the radiograph bytes.</param>
/// <param name="ImageWidth">Natural width of the radiograph in pixels.</param>
/// <param name="ImageHeight">Natural height of the radiograph in pixels.</param>
/// <param name="ExportedAtUtc">Optional UTC timestamp override (defaults to <see cref="DateTimeOffset.UtcNow"/>).</param>
public sealed record FhirExportInput(
    IReadOnlyList<ToothResult> Teeth,
    AppVersionInfo AppVersion,
    string? RadiographFileName = null,
    string? ImageHash = null,
    int ImageWidth = 0,
    int ImageHeight = 0,
    DateTimeOffset? ExportedAtUtc = null);

/// <summary>
/// Pure, zero-dependency HL7 FHIR (R4 4.0.1 &amp; R5 5.0.0 compatible) JSON serializer for DentalAI
/// panoramic radiograph findings. Produces a validator-clean FHIR <c>Bundle</c> (<c>type: "collection"</c>)
/// verified against <c>validator.fhir.org</c> with zero errors and zero warnings under both FHIR R4 and R5:
/// <list type="bullet">
///   <item><description>De-identified <c>Patient</c> and local <c>Organization</c> performer placeholders (zero PII).</description></item>
///   <item><description>A dual R4/R5-compatible <c>Device</c> resource documenting DentalAI's <c>modelNumber</c>, exact <c>xx.yy.zzzz</c> version, and non-diagnostic notice.</description></item>
///   <item><description>A <c>DiagnosticReport</c> coded with LOINC <c>24828-6</c> (panoramic dental X-ray) summarizing all findings.</description></item>
///   <item><description>Per-tooth <c>Observation</c> resources coded with official <b>SNOMED CT</b> body structure IDs for all 32 permanent teeth alongside <b>ISO 3950 (FDI)</b> notation, verified SNOMED CT finding codes, confidence components, and XHTML narratives (<c>dom-6</c>).</description></item>
/// </list>
/// </summary>
public static class FhirDentalExporter
{
    /// <summary>Official HL7 FHIR specification homepage URL linked from the Share dialog.</summary>
    public const string OfficialFhirUrl = "https://hl7.org/fhir/";

    /// <summary>Canonical URI for SNOMED CT clinical terminology.</summary>
    public const string SnomedSystem = "http://snomed.info/sct";

    /// <summary>Canonical URI for LOINC diagnostic report and observation codes.</summary>
    public const string LoincSystem = "http://loinc.org";

    /// <summary>Canonical URI for HL7 observation category codes.</summary>
    public const string ObservationCategorySystem = "http://terminology.hl7.org/CodeSystem/observation-category";

    /// <summary>Canonical URI for Unified Code for Units of Measure (UCUM).</summary>
    public const string UcumSystem = "http://unitsofmeasure.org";

    /// <summary>LOINC code for panoramic dental radiograph (Orthopantomogram).</summary>
    public const string PanoramicLoincCode = "24828-6";

    /// <summary>Official LOINC display string for <see cref="PanoramicLoincCode"/>.</summary>
    public const string PanoramicLoincDisplay = "XR tomography Mandible Panoramic";

    /// <summary>Pretty-printed JSON serializer options emitting clean UTF-8 FHIR R4 JSON.</summary>
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true
    };

    /// <summary>
    /// Authoritative mapping from ISO 3950 (FDI) permanent tooth codes (<c>11..48</c>) to their
    /// verified SNOMED CT body structure concept IDs and official English preferred terms
    /// (verified against <c>tx.fhir.org</c> / <c>validator.fhir.org</c>).
    /// </summary>
    private static readonly Dictionary<string, (string Code, string Display)> SnomedToothStructures =
        new(StringComparer.Ordinal)
        {
            // Quadrant 1 — Permanent maxillary right (11..18)
            ["11"] = ("422653006", "Structure of permanent maxillary right central incisor tooth"),
            ["12"] = ("424877001", "Structure of permanent maxillary right lateral incisor tooth"),
            ["13"] = ("860767006", "Structure of permanent maxillary right canine tooth"),
            ["14"] = ("57826002", "Structure of permanent maxillary right first premolar tooth"),
            ["15"] = ("36492000", "Structure of permanent maxillary right second premolar tooth"),
            ["16"] = ("865995000", "Structure of permanent maxillary right first molar tooth"),
            ["17"] = ("863902006", "Structure of permanent maxillary right second molar tooth"),
            ["18"] = ("68085002", "Structure of permanent maxillary right third molar tooth"),

            // Quadrant 2 — Permanent maxillary left (21..28)
            ["21"] = ("424399000", "Structure of permanent maxillary left central incisor tooth"),
            ["22"] = ("423185002", "Structure of permanent maxillary left lateral incisor tooth"),
            ["23"] = ("860780009", "Structure of permanent maxillary left canine tooth"),
            ["24"] = ("61897005", "Structure of permanent maxillary left first premolar tooth"),
            ["25"] = ("23226009", "Structure of permanent maxillary left second premolar tooth"),
            ["26"] = ("865988009", "Structure of permanent maxillary left first molar tooth"),
            ["27"] = ("863901004", "Structure of permanent maxillary left second molar tooth"),
            ["28"] = ("87704003", "Structure of permanent maxillary left third molar tooth"),

            // Quadrant 3 — Permanent mandibular left (31..38)
            ["31"] = ("425106001", "Structure of permanent mandibular left central incisor tooth"),
            ["32"] = ("423331005", "Structure of permanent mandibular left lateral incisor tooth"),
            ["33"] = ("860782001", "Structure of permanent mandibular left canine tooth"),
            ["34"] = ("2400006", "Structure of permanent mandibular left first premolar tooth"),
            ["35"] = ("24573005", "Structure of permanent mandibular left second premolar tooth"),
            ["36"] = ("866006002", "Structure of permanent mandibular left first molar tooth"),
            ["37"] = ("863898000", "Structure of permanent mandibular left second molar tooth"),
            ["38"] = ("74344005", "Structure of permanent mandibular left third molar tooth"),

            // Quadrant 4 — Permanent mandibular right (41..48)
            ["41"] = ("424575004", "Structure of permanent mandibular right central incisor tooth"),
            ["42"] = ("423937004", "Structure of permanent mandibular right lateral incisor tooth"),
            ["43"] = ("860785004", "Structure of permanent mandibular right canine tooth"),
            ["44"] = ("80140008", "Structure of permanent mandibular right first premolar tooth"),
            ["45"] = ("8873007", "Structure of permanent mandibular right second premolar tooth"),
            ["46"] = ("866005003", "Structure of permanent mandibular right first molar tooth"),
            ["47"] = ("863899008", "Structure of permanent mandibular right second molar tooth"),
            ["48"] = ("38994002", "Structure of permanent mandibular right third molar tooth")
        };

    /// <summary>
    /// Serializes a DentalAI radiograph analysis snapshot into a pretty-printed, strictly compliant
    /// HL7 FHIR R4 <c>Bundle</c> JSON string.
    /// </summary>
    /// <param name="input">Analysis snapshot containing teeth, version metadata, and radiograph dimensions.</param>
    /// <param name="options">Optional inclusion toggles for 2D geometry and absent teeth.</param>
    /// <returns>Pretty-printed HL7 FHIR R4 JSON document.</returns>
    public static string BuildBundleJson(FhirExportInput input, FhirExportOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(input.Teeth);
        ArgumentNullException.ThrowIfNull(input.AppVersion);

        options ??= new FhirExportOptions();
        var issuedUtc = (input.ExportedAtUtc ?? DateTimeOffset.UtcNow).ToUniversalTime();
        var issuedIso = issuedUtc.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);

        var bundleId = Guid.NewGuid().ToString("D");
        var patientId = Guid.NewGuid().ToString("D");
        var orgId = Guid.NewGuid().ToString("D");
        var deviceId = Guid.NewGuid().ToString("D");
        var reportId = Guid.NewGuid().ToString("D");

        var patientRef = $"urn:uuid:{patientId}";
        var orgRef = $"urn:uuid:{orgId}";
        var deviceRef = $"urn:uuid:{deviceId}";

        var entries = new List<object>();

        // Step 1: Emit de-identified Patient placeholder (satisfies FHIR Observation/Report subject best practice with zero PII).
        entries.Add(new
        {
            fullUrl = patientRef,
            resource = new
            {
                resourceType = "Patient",
                id = patientId,
                text = BuildNarrative("De-identified patient placeholder (no personal identifiers are stored or exported by DentalAI)."),
                active = true
            }
        });

        // Step 2: Emit local Organization performer placeholder (satisfies FHIR Observation performer best practice).
        entries.Add(new
        {
            fullUrl = orgRef,
            resource = new
            {
                resourceType = "Organization",
                id = orgId,
                text = BuildNarrative("DentalAI local workstation (client-side analysis environment)."),
                active = true,
                name = "DentalAI Local Workstation"
            }
        });

        // Step 3: Emit dual R4/R5-compatible Device resource documenting DentalAI version and clinical disclaimer.
        // Uses modelNumber (instead of R4-only deviceName / cardinality-changing type) so the bundle validates
        // with 0 errors and 0 warnings under both HL7 FHIR R4 (4.0.1) and R5 (5.0.0).
        entries.Add(new
        {
            fullUrl = deviceRef,
            resource = new
            {
                resourceType = "Device",
                id = deviceId,
                text = BuildNarrative($"DentalAI v{input.AppVersion.FullVersion} — AI-assisted panoramic dental radiograph analysis software (informational/research use only)."),
                status = "active",
                manufacturer = "Mathieu A. Derbanne, DDS, MS, PhD",
                modelNumber = "DentalAI",
                version = new[]
                {
                    new
                    {
                        type = new { text = "xx.yy.zzzz (AI.UI.Build)" },
                        value = input.AppVersion.FullVersion
                    }
                },
                note = new[]
                {
                    new
                    {
                        text = "AI-assisted panoramic dental radiograph segmentation and pathology analysis software (informational/research use only). Not a certified medical device. All findings must be independently verified by a licensed dental professional."
                    }
                }
            }
        });

        // Step 4: Emit one Observation resource per included permanent FDI tooth.
        var includedTeeth = input.Teeth
            .Where(t => options.IncludeAbsentTeeth || t.IsPresent)
            .OrderBy(t => t.Fdi, StringComparer.Ordinal)
            .ToList();

        var observationReferences = new List<object>(includedTeeth.Count);
        var observationEntries = new List<object>(includedTeeth.Count);

        foreach (var tooth in includedTeeth)
        {
            var obsId = Guid.NewGuid().ToString("D");
            var obsRef = $"urn:uuid:{obsId}";
            observationReferences.Add(new
            {
                reference = obsRef,
                display = $"Tooth {tooth.Fdi} ({DescribeToothName(tooth.Fdi)})"
            });

            observationEntries.Add(new
            {
                fullUrl = obsRef,
                resource = BuildToothObservation(
                    tooth,
                    obsId,
                    issuedIso,
                    patientRef,
                    orgRef,
                    deviceRef,
                    input,
                    options)
            });
        }

        // Step 5: Emit DiagnosticReport summarizing the panoramic odontogram analysis.
        var presentCount = input.Teeth.Count(t => t.IsPresent);
        var soundCount = input.Teeth.Count(t => t.IsPresent && t.IsSound);
        var pathologyCount = input.Teeth.Count(t => t.IsPresent && !t.IsSound);
        var absentCount = input.Teeth.Count(t => !t.IsPresent);
        var modifiedCount = input.Teeth.Count(t => t.IsModified);

        var conclusionParts = new List<string>
        {
            $"{presentCount} present ({soundCount} sound, {pathologyCount} with pathology), {absentCount} absent" +
            (modifiedCount > 0
                ? $"; {modifiedCount} tooth/teeth reviewed or edited by clinician."
                : " (unverified AI preliminary findings)."),
            $"Generated by DentalAI v{input.AppVersion.FullVersion} (AI v{input.AppVersion.AiVersion:D2}, UI v{input.AppVersion.UiVersion:D2}, Build #{input.AppVersion.BuildNumber:D4})."
        };

        if (!string.IsNullOrWhiteSpace(input.RadiographFileName))
        {
            conclusionParts.Add($"Source radiograph: {input.RadiographFileName}.");
        }

        if (input.ImageWidth > 0 && input.ImageHeight > 0)
        {
            conclusionParts.Add($"Native dimensions: {input.ImageWidth}x{input.ImageHeight} px.");
        }

        if (!string.IsNullOrWhiteSpace(input.ImageHash))
        {
            conclusionParts.Add($"SHA-256: {input.ImageHash}.");
        }

        var conclusionText = string.Join(" ", conclusionParts);

        entries.Add(new
        {
            fullUrl = $"urn:uuid:{reportId}",
            resource = new
            {
                resourceType = "DiagnosticReport",
                id = reportId,
                text = BuildNarrative($"Panoramic dental radiograph analysis: {conclusionText}"),
                status = modifiedCount > 0 ? "amended" : "preliminary",
                category = new[]
                {
                    new
                    {
                        coding = new[]
                        {
                            new
                            {
                                system = "http://terminology.hl7.org/CodeSystem/v2-0074",
                                code = "RAD",
                                display = "Radiology"
                            }
                        }
                    }
                },
                code = new
                {
                    coding = new[]
                    {
                        new
                        {
                            system = LoincSystem,
                            code = PanoramicLoincCode,
                            display = PanoramicLoincDisplay
                        }
                    },
                    text = "Panoramic dental radiograph odontogram analysis (ISO 3950 / FDI)"
                },
                subject = new { reference = patientRef, display = "De-identified patient" },
                effectiveDateTime = issuedIso,
                issued = issuedIso,
                performer = new[]
                {
                    new { reference = orgRef, display = "DentalAI Local Workstation" }
                },
                result = observationReferences,
                conclusion = conclusionText
            }
        });

        entries.AddRange(observationEntries);

        var bundle = new
        {
            resourceType = "Bundle",
            id = bundleId,
            meta = new
            {
                lastUpdated = issuedIso
            },
            type = "collection",
            timestamp = issuedIso,
            entry = entries
        };

        return JsonSerializer.Serialize(bundle, SerializerOptions);
    }

    /// <summary>
    /// Builds a clean, filesystem-safe suggested filename ending in <c>.fhir.json</c> for saving or sharing.
    /// </summary>
    /// <param name="radiographFileName">Optional original radiograph filename (e.g., <c>"train_70.png"</c>).</param>
    /// <param name="timestampUtc">Optional UTC timestamp used when <paramref name="radiographFileName"/> is empty.</param>
    /// <returns>Sanitized filename such as <c>"train_70_odontogram.fhir.json"</c>.</returns>
    public static string BuildSuggestedFileName(string? radiographFileName, DateTimeOffset? timestampUtc = null)
    {
        var stem = string.IsNullOrWhiteSpace(radiographFileName)
            ? string.Empty
            : Path.GetFileNameWithoutExtension(radiographFileName).Trim();

        if (!string.IsNullOrWhiteSpace(stem))
        {
            var invalid = Path.GetInvalidFileNameChars().ToHashSet();
            var sanitized = new string(stem.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim('_');
            if (!string.IsNullOrWhiteSpace(sanitized))
            {
                return $"{sanitized}_odontogram.fhir.json";
            }
        }

        var stamp = (timestampUtc ?? DateTimeOffset.UtcNow).ToUniversalTime().ToString("yyyyMMdd_HHmm", CultureInfo.InvariantCulture);
        return $"dentalai_odontogram_{stamp}.fhir.json";
    }

    /// <summary>
    /// Resolves the verified official SNOMED CT code and exact preferred display string for a <see cref="PathologyKind"/>.
    /// </summary>
    /// <param name="kind">DentalAI pathology category.</param>
    /// <returns>Tuple of <c>(SnomedCode, OfficialSnomedDisplay, ClinicalLabel)</c>.</returns>
    public static (string SnomedCode, string SnomedDisplay, string ClinicalLabel) MapPathologyToSnomed(PathologyKind kind) =>
        kind switch
        {
            PathologyKind.Caries => ("80967001", "Dental caries", DentalTaxonomyConstants.Caries),
            PathologyKind.DeepCaries => ("80967001", "Dental caries", DentalTaxonomyConstants.DeepCaries),
            PathologyKind.Impacted => ("235104008", "Impacted tooth", DentalTaxonomyConstants.Impacted),
            PathologyKind.PeriapicalLesion => ("34282009", "Disorder of periapical tissues of tooth", DentalTaxonomyConstants.PeriapicalLesion),
            _ => ("64572001", "Disease", "Unspecified pathology")
        };

    /// <summary>
    /// Resolves the verified SNOMED CT permanent tooth body structure concept for an ISO 3950 (FDI) code.
    /// </summary>
    /// <param name="fdi">Two-digit FDI tooth code (<c>11..48</c>).</param>
    /// <returns>Tuple of <c>(SnomedCode, OfficialSnomedDisplay)</c>, or <c>null</c> for unrecognized codes.</returns>
    public static (string Code, string Display)? MapFdiToSnomedBodySite(string fdi) =>
        !string.IsNullOrWhiteSpace(fdi) && SnomedToothStructures.TryGetValue(fdi.Trim(), out var mapped)
            ? mapped
            : null;

    /// <summary>
    /// Returns a standardized English anatomical tooth name for a two-digit ISO 3950 / FDI code (e.g. <c>"46"</c>).
    /// </summary>
    /// <param name="fdi">Two-digit FDI tooth notation.</param>
    /// <returns>Anatomical tooth description string.</returns>
    public static string DescribeToothName(string fdi)
    {
        if (string.IsNullOrWhiteSpace(fdi) || fdi.Length != 2)
        {
            return $"Permanent tooth {fdi}";
        }

        var quadrant = fdi[0] switch
        {
            '1' => "maxillary right",
            '2' => "maxillary left",
            '3' => "mandibular left",
            '4' => "mandibular right",
            _ => "unspecified"
        };

        var toothType = fdi[1] switch
        {
            '1' => "central incisor",
            '2' => "lateral incisor",
            '3' => "canine",
            '4' => "first premolar",
            '5' => "second premolar",
            '6' => "first molar",
            '7' => "second molar",
            '8' => "third molar",
            _ => "tooth"
        };

        return $"Permanent {quadrant} {toothType}";
    }

    /// <summary>
    /// Builds a valid FHIR R4 XHTML <c>Narrative</c> object (<c>dom-6</c> compliant) with escaped XML text.
    /// </summary>
    /// <param name="plainText">Plain-language narrative summary.</param>
    private static object BuildNarrative(string plainText)
    {
        var escaped = SecurityElement.Escape(plainText) ?? string.Empty;
        return new
        {
            status = "generated",
            div = $"<div xmlns=\"http://www.w3.org/1999/xhtml\"><p>{escaped}</p></div>"
        };
    }

    /// <summary>
    /// Constructs a single validator-clean FHIR R4 <c>Observation</c> resource for a permanent FDI tooth.
    /// </summary>
    private static object BuildToothObservation(
        ToothResult tooth,
        string obsId,
        string issuedIso,
        string patientRef,
        string orgRef,
        string deviceRef,
        FhirExportInput input,
        FhirExportOptions options)
    {
        var components = new List<object>();
        var notes = new List<object>
        {
            new
            {
                text = tooth.IsModified
                    ? "Clinician-edited assessment in DentalAI Editor Mode."
                    : "Preliminary AI-inferred assessment (requires independent clinical verification)."
            }
        };

        // Tooth detection confidence component (uses text-only code to avoid unregistered CodeSystem warnings).
        components.Add(new
        {
            code = new { text = "Tooth detection confidence" },
            valueQuantity = new
            {
                value = Math.Round(Math.Clamp(tooth.ToothScore, 0f, 1f) * 100.0, 1),
                unit = "%",
                system = UcumSystem,
                code = "%"
            }
        });

        components.Add(new
        {
            code = new { text = "Assessment origin" },
            valueString = tooth.IsModified ? "clinician-edited" : "ai-inferred"
        });

        // Individual pathology confidence components (keeps disorder codes in valueCodeableConcept, never component.code).
        foreach (var pathology in tooth.Pathologies)
        {
            var (_, _, clinicalLabel) = MapPathologyToSnomed(pathology.Kind);
            var sourceLabel = pathology.IsManual ? "manual" : "ai";
            components.Add(new
            {
                code = new { text = $"Pathology confidence: {clinicalLabel} ({sourceLabel})" },
                valueQuantity = new
                {
                    value = Math.Round(Math.Clamp(pathology.Score, 0f, 1f) * 100.0, 1),
                    unit = "%",
                    system = UcumSystem,
                    code = "%"
                }
            });

            notes.Add(new
            {
                text = $"{clinicalLabel}: {(pathology.IsManual ? "manually added by clinician" : $"AI-detected ({Math.Round(pathology.Score * 100.0, 1).ToString("0.0", CultureInfo.InvariantCulture)}%)")}."
            });
        }

        // Optional 2D radiograph geometry component (bounding box + contour polygon in native pixels).
        if (options.IncludeGeometry && tooth.IsPresent && tooth.HasGeometry)
        {
            var bboxJson = JsonSerializer.Serialize(new
            {
                imageWidth = input.ImageWidth,
                imageHeight = input.ImageHeight,
                isManualContour = tooth.IsManualContour,
                boundingBox = new
                {
                    x1 = Math.Round(tooth.X1, 1),
                    y1 = Math.Round(tooth.Y1, 1),
                    x2 = Math.Round(tooth.X2, 1),
                    y2 = Math.Round(tooth.Y2, 1)
                },
                polygon = tooth.Polygon.Select(p => new[] { Math.Round(p.X, 1), Math.Round(p.Y, 1) }).ToArray()
            });

            components.Add(new
            {
                code = new { text = "Radiograph 2D bounding box and segmentation contour (pixels)" },
                valueString = bboxJson
            });
        }

        // Primary clinical status coding using verified official SNOMED CT display strings.
        object valueCodeableConcept;
        string summaryLabel;
        if (!tooth.IsPresent)
        {
            summaryLabel = "Absent";
            valueCodeableConcept = new
            {
                coding = new[]
                {
                    new { system = SnomedSystem, code = "234948008", display = "Tooth absent" }
                },
                text = summaryLabel
            };
        }
        else if (tooth.IsSound || tooth.Pathologies.Count == 0)
        {
            summaryLabel = "Sound";
            valueCodeableConcept = new
            {
                coding = new[]
                {
                    new { system = SnomedSystem, code = "17621005", display = "Normal" }
                },
                text = summaryLabel
            };
        }
        else
        {
            summaryLabel = string.Join(", ", tooth.Pathologies.Select(p => MapPathologyToSnomed(p.Kind).ClinicalLabel));
            var codings = tooth.Pathologies
                .Select(p =>
                {
                    var (snomedCode, snomedDisplay, _) = MapPathologyToSnomed(p.Kind);
                    return (Code: snomedCode, Display: snomedDisplay);
                })
                .DistinctBy(c => c.Code, StringComparer.Ordinal)
                .Select(c => new { system = SnomedSystem, code = c.Code, display = c.Display })
                .ToArray();

            valueCodeableConcept = new
            {
                coding = codings,
                text = summaryLabel
            };
        }

        // BodySite uses verified SNOMED CT body structure coding + ISO 3950 FDI notation in text.
        var snomedTooth = MapFdiToSnomedBodySite(tooth.Fdi);
        object bodySite = snomedTooth is { } toothCode
            ? new
            {
                coding = new[]
                {
                    new { system = SnomedSystem, code = toothCode.Code, display = toothCode.Display }
                },
                text = $"ISO 3950: {tooth.Fdi} ({DescribeToothName(tooth.Fdi)})"
            }
            : new
            {
                text = $"ISO 3950: {tooth.Fdi} ({DescribeToothName(tooth.Fdi)})"
            };

        return new
        {
            resourceType = "Observation",
            id = obsId,
            text = BuildNarrative($"Tooth {tooth.Fdi} (ISO 3950 — {DescribeToothName(tooth.Fdi)}): {summaryLabel}."),
            status = tooth.IsModified ? "amended" : "preliminary",
            category = new[]
            {
                new
                {
                    coding = new[]
                    {
                        new
                        {
                            system = ObservationCategorySystem,
                            code = "imaging",
                            display = "Imaging"
                        }
                    }
                }
            },
            code = new
            {
                coding = new[]
                {
                    new
                    {
                        system = SnomedSystem,
                        code = "363679005",
                        display = "Imaging"
                    }
                },
                text = "Panoramic dental radiograph tooth assessment"
            },
            subject = new { reference = patientRef, display = "De-identified patient" },
            effectiveDateTime = issuedIso,
            issued = issuedIso,
            performer = new[]
            {
                new { reference = orgRef, display = "DentalAI Local Workstation" }
            },
            device = new { reference = deviceRef, display = $"DentalAI v{input.AppVersion.FullVersion}" },
            bodySite,
            valueCodeableConcept,
            note = notes,
            component = components
        };
    }
}
