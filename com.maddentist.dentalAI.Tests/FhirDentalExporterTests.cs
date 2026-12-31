using System.Text.Json;
using com.maddentist.dentalAI.SharedUI.Helpers;
using com.maddentist.dentalAI.SharedUI.Models;
using Xunit;

namespace com.maddentist.dentalAI.Tests;

/// <summary>
/// Unit tests verifying <see cref="FhirDentalExporter"/> strict HL7 FHIR R4 (4.0.1) <c>Bundle</c>
/// compliance, 32-tooth SNOMED CT + ISO 3950 mappings, verified pathology coding, narratives,
/// AI vs. clinician-edited status mapping, optional geometry/absent filtering, and safe filenames.
/// </summary>
public sealed class FhirDentalExporterTests
{
    /// <summary>Shared sample application version used across FHIR export unit tests.</summary>
    private static readonly AppVersionInfo SampleVersion = new(13, 8, 90, "2026-12-31T12:00:00Z", "abc1234");

    /// <summary>
    /// Verifies that all 32 permanent ISO 3950 (FDI) tooth codes (<c>11..48</c>) resolve to
    /// distinct, non-empty verified SNOMED CT body structure codes and display strings.
    /// </summary>
    [Fact]
    public void MapFdiToSnomedBodySite_CoversAll32PermanentTeethUniquely()
    {
        var seenCodes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var q in new[] { 1, 2, 3, 4 })
        {
            for (var n = 1; n <= 8; n++)
            {
                var fdi = $"{q}{n}";
                var mapped = FhirDentalExporter.MapFdiToSnomedBodySite(fdi);
                Assert.NotNull(mapped);
                Assert.False(string.IsNullOrWhiteSpace(mapped!.Value.Code));
                Assert.Contains("tooth", mapped.Value.Display, StringComparison.OrdinalIgnoreCase);
                Assert.True(seenCodes.Add(mapped.Value.Code), $"Duplicate SNOMED code for FDI {fdi}.");
            }
        }

        Assert.Equal(32, seenCodes.Count);
    }

    /// <summary>
    /// Verifies that <see cref="FhirDentalExporter.BuildBundleJson"/> emits a strictly valid FHIR R4 Bundle
    /// containing de-identified Patient, Organization, Device, DiagnosticReport (LOINC 24828-6),
    /// and tooth Observations with verified SNOMED CT codes, ISO 3950 labels, and XHTML narratives.
    /// </summary>
    [Fact]
    public void BuildBundleJson_ProducesStrictFhirR4BundleWithSnomedLoincAndNarratives()
    {
        var teeth = new ToothResult[]
        {
            new(
                Fdi: "16",
                Status: "Sound",
                IsPresent: true,
                IsSound: true,
                ToothScore: 0.96f,
                X1: 100, Y1: 80, X2: 180, Y2: 240,
                Polygon: [new(100, 80), new(180, 80), new(180, 240), new(100, 240)],
                Pathologies: [],
                IsModified: false),
            new(
                Fdi: "46",
                Status: "Deep Caries, Periapical Lesion",
                IsPresent: true,
                IsSound: false,
                ToothScore: 0.93f,
                X1: 200, Y1: 300, X2: 290, Y2: 470,
                Polygon: [new(200, 300), new(290, 300), new(290, 470)],
                Pathologies:
                [
                    new(PathologyKind.DeepCaries, "Deep Caries", 0.88f, IsManual: false),
                    new(PathologyKind.PeriapicalLesion, "Periapical Lesion", 1.0f, IsManual: true)
                ],
                IsModified: true),
            new(
                Fdi: "18",
                Status: "Absent",
                IsPresent: false,
                IsSound: false,
                ToothScore: 0f,
                X1: 0, Y1: 0, X2: 0, Y2: 0,
                Polygon: [],
                Pathologies: [],
                IsModified: false)
        };

        var input = new FhirExportInput(
            Teeth: teeth,
            AppVersion: SampleVersion,
            RadiographFileName: "patient_opg_01.png",
            ImageHash: "deadbeef",
            ImageWidth: 2000,
            ImageHeight: 1000,
            ExportedAtUtc: new DateTimeOffset(2026, 12, 31, 12, 30, 0, TimeSpan.Zero));

        var json = FhirDentalExporter.BuildBundleJson(input, new FhirExportOptions(IncludeGeometry: true, IncludeAbsentTeeth: true));
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        Assert.Equal("Bundle", root.GetProperty("resourceType").GetString());
        Assert.Equal("collection", root.GetProperty("type").GetString());

        var entries = root.GetProperty("entry").EnumerateArray().ToList();
        // 1 Patient + 1 Organization + 1 Device + 1 DiagnosticReport + 3 Tooth Observations = 7 entries
        Assert.Equal(7, entries.Count);

        // Every domain resource carries a generated XHTML narrative (dom-6 compliance).
        foreach (var entry in entries)
        {
            var res = entry.GetProperty("resource");
            var narrative = res.GetProperty("text");
            Assert.Equal("generated", narrative.GetProperty("status").GetString());
            Assert.Contains("http://www.w3.org/1999/xhtml", narrative.GetProperty("div").GetString(), StringComparison.Ordinal);
        }

        Assert.Equal("Patient", entries[0].GetProperty("resource").GetProperty("resourceType").GetString());
        Assert.Equal("Organization", entries[1].GetProperty("resource").GetProperty("resourceType").GetString());

        var device = entries[2].GetProperty("resource");
        Assert.Equal("Device", device.GetProperty("resourceType").GetString());
        Assert.Equal("DentalAI", device.GetProperty("modelNumber").GetString());
        Assert.Equal("13.08.0090", device.GetProperty("version")[0].GetProperty("value").GetString());
        // Ensures dual FHIR R4 (4.0.1) & R5 (5.0.0) compatibility (deviceName was renamed and type became an array in R5).
        Assert.False(device.TryGetProperty("deviceName", out _));
        Assert.False(device.TryGetProperty("type", out _));

        var report = entries[3].GetProperty("resource");
        Assert.Equal("DiagnosticReport", report.GetProperty("resourceType").GetString());
        Assert.Equal("amended", report.GetProperty("status").GetString());
        Assert.Equal(FhirDentalExporter.LoincSystem, report.GetProperty("code").GetProperty("coding")[0].GetProperty("system").GetString());
        Assert.Equal(FhirDentalExporter.PanoramicLoincCode, report.GetProperty("code").GetProperty("coding")[0].GetProperty("code").GetString());
        Assert.Equal(3, report.GetProperty("result").GetArrayLength());

        // Observations are sorted by FDI: 16, 18, 46.
        var obs16 = entries[4].GetProperty("resource");
        Assert.Equal("preliminary", obs16.GetProperty("status").GetString());
        Assert.Equal("865995000", obs16.GetProperty("bodySite").GetProperty("coding")[0].GetProperty("code").GetString());
        Assert.Contains("ISO 3950: 16", obs16.GetProperty("bodySite").GetProperty("text").GetString(), StringComparison.Ordinal);
        Assert.Equal("17621005", obs16.GetProperty("valueCodeableConcept").GetProperty("coding")[0].GetProperty("code").GetString());

        var obs18 = entries[5].GetProperty("resource");
        Assert.Equal("68085002", obs18.GetProperty("bodySite").GetProperty("coding")[0].GetProperty("code").GetString());
        Assert.Equal("234948008", obs18.GetProperty("valueCodeableConcept").GetProperty("coding")[0].GetProperty("code").GetString());

        var obs46 = entries[6].GetProperty("resource");
        Assert.Equal("amended", obs46.GetProperty("status").GetString());
        Assert.Equal("866005003", obs46.GetProperty("bodySite").GetProperty("coding")[0].GetProperty("code").GetString());
        var snomedCodes46 = obs46.GetProperty("valueCodeableConcept").GetProperty("coding")
            .EnumerateArray()
            .Select(c => (Code: c.GetProperty("code").GetString(), Display: c.GetProperty("display").GetString()))
            .ToList();
        Assert.Contains(("80967001", "Dental caries"), snomedCodes46);
        Assert.Contains(("34282009", "Disorder of periapical tissues of tooth"), snomedCodes46);

        // Geometry component is included for present tooth with polygon.
        Assert.Contains("Radiograph 2D bounding box and segmentation contour (pixels)", json, StringComparison.Ordinal);
    }

    /// <summary>
    /// Verifies that disabling <see cref="FhirExportOptions.IncludeAbsentTeeth"/> and
    /// <see cref="FhirExportOptions.IncludeGeometry"/> omits absent teeth and geometry components cleanly.
    /// </summary>
    [Fact]
    public void BuildBundleJson_RespectsIncludeAbsentAndIncludeGeometryOptions()
    {
        var teeth = new ToothResult[]
        {
            new("11", "Sound", true, true, 0.99f, 10, 10, 50, 80, [new(10, 10), new(50, 10), new(50, 80)], []),
            new("18", "Absent", false, false, 0f, 0, 0, 0, 0, [], [])
        };

        var input = new FhirExportInput(teeth, SampleVersion, ImageWidth: 1000, ImageHeight: 500);
        var json = FhirDentalExporter.BuildBundleJson(input, new FhirExportOptions(IncludeGeometry: false, IncludeAbsentTeeth: false));

        using var doc = JsonDocument.Parse(json);
        var entries = doc.RootElement.GetProperty("entry").EnumerateArray().ToList();

        // 1 Patient + 1 Organization + 1 Device + 1 DiagnosticReport + 1 present tooth (absent 18 excluded) = 5 entries.
        Assert.Equal(5, entries.Count);
        Assert.DoesNotContain("Radiograph 2D bounding box", json, StringComparison.Ordinal);
        Assert.Equal("preliminary", entries[3].GetProperty("resource").GetProperty("status").GetString());
    }

    /// <summary>
    /// Verifies suggested <c>.fhir.json</c> filename sanitization for named and unnamed radiographs.
    /// </summary>
    [Fact]
    public void BuildSuggestedFileName_SanitizesRadiographNameOrUsesTimestampFallback()
    {
        var ts = new DateTimeOffset(2026, 12, 31, 13, 45, 0, TimeSpan.Zero);

        Assert.Equal("train_70_odontogram.fhir.json", FhirDentalExporter.BuildSuggestedFileName("train_70.png", ts));
        Assert.Equal("dentalai_odontogram_20261231_1345.fhir.json", FhirDentalExporter.BuildSuggestedFileName(null, ts));
        Assert.Equal("Permanent mandibular right first molar", FhirDentalExporter.DescribeToothName("46"));
    }
}
