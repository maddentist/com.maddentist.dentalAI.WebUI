using com.maddentist.dentalAI.SharedUI.Models;

namespace com.maddentist.dentalAI.SharedUI.Services;

/// <summary>
/// Result of checking whether a pre-anonymization radiograph hash is already stored on the review server.
/// </summary>
/// <param name="Known">True when the radiograph already exists in cloud storage (only annotations need to be uploaded).</param>
/// <param name="ImageId">Opaque server-assigned image identifier when <paramref name="Known"/> is true; otherwise null.</param>
public sealed record ReviewCheckResult(bool Known, string? ImageId);

/// <summary>
/// Outcome of submitting an annotation record for clinician review.
/// </summary>
/// <param name="Success">True when the submission was accepted by the review backend.</param>
/// <param name="StoredNewImage">True when the anonymized PNG image was uploaded and stored for the first time.</param>
/// <param name="SubmissionId">Server-assigned submission identifier when successful.</param>
/// <param name="ImageId">Server-assigned anonymized image identifier when successful.</param>
/// <param name="NeedsAnonymizedImage">True when the radiograph is unknown to the server and an anonymized PNG must be supplied.</param>
/// <param name="ReplacedExisting">True when this submission updated an earlier submission from the same installation for the same radiograph.</param>
/// <param name="ErrorMessage">Optional diagnostic message when <paramref name="Success"/> is false.</param>
public sealed record ReviewSubmissionOutcome(
    bool Success,
    bool StoredNewImage = false,
    string? SubmissionId = null,
    string? ImageId = null,
    bool NeedsAnonymizedImage = false,
    bool ReplacedExisting = false,
    string? ErrorMessage = null);

/// <summary>
/// Submits clinician-reviewed annotations (and, only when not yet known on the server, the
/// metadata-stripped anonymized PNG radiograph) to the DentalAI Review Worker after explicit user consent.
/// </summary>
public interface IAnnotationReviewSubmissionService
{
    /// <summary>
    /// Queries the review server using the pre-anonymization SHA-256 hash to test whether the
    /// radiograph is already known (the server HMAC-hashes the digest before lookup).
    /// </summary>
    /// <param name="originalHash">Lowercase 64-char SHA-256 hex digest of the raw radiograph bytes prior to anonymization.</param>
    /// <param name="cancellationToken">Optional cancellation token.</param>
    Task<ReviewCheckResult> CheckImageKnownAsync(string originalHash, CancellationToken cancellationToken = default);

    /// <summary>
    /// Submits an annotation record for review after explicit user consent.
    /// Checks <paramref name="originalHash"/> first; uploads <paramref name="anonymizedPngBytes"/> only when unknown.
    /// </summary>
    /// <param name="originalHash">Lowercase 64-char SHA-256 hex digest computed prior to anonymization.</param>
    /// <param name="record">Annotation record containing baseline AI and clinician-edited tooth results.</param>
    /// <param name="anonymizedPngBytes">Metadata-stripped anonymized PNG bytes (required only if the radiograph is unknown).</param>
    /// <param name="consentConfirmed">Must be <c>true</c>; otherwise no network request is performed.</param>
    /// <param name="modelVersion">Optional AI model version string.</param>
    /// <param name="clientVersion">Optional DentalAI client version string.</param>
    /// <param name="clientId">Optional anonymous installation UUID so repeated submissions from this client replace the previous one.</param>
    /// <param name="cancellationToken">Optional cancellation token.</param>
    Task<ReviewSubmissionOutcome> SubmitForReviewAsync(
        string originalHash,
        RadiographRecord record,
        byte[]? anonymizedPngBytes,
        bool consentConfirmed,
        string? modelVersion = null,
        string? clientVersion = null,
        string? clientId = null,
        CancellationToken cancellationToken = default);
}
