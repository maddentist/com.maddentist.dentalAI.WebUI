using com.maddentist.dentalAI.SharedUI.Models;

namespace com.maddentist.dentalAI.SharedUI.Services;

/// <summary>
/// Payload describing a study ready to be presented in the opt-in review submission consent dialog.
/// </summary>
/// <param name="OriginalHash">Lowercase SHA-256 hex digest computed from the raw radiograph bytes prior to anonymization.</param>
/// <param name="Record">Annotation snapshot containing baseline AI and clinician-edited tooth results.</param>
/// <param name="AnonymizedPngBytes">Optional metadata-stripped anonymized PNG bytes captured from the de-identified canvas.</param>
/// <param name="HasUnresolvedPhi">True when unredacted PHI warnings remain active on the source canvas.</param>
public sealed record ReviewSubmissionRequest(
    string OriginalHash,
    RadiographRecord Record,
    byte[]? AnonymizedPngBytes = null,
    bool HasUnresolvedPhi = false);

/// <summary>
/// Coordinates opening the shared <c>ReviewSubmissionConsentDialog</c> hosted in <c>MainLayout</c>
/// from any page or dialog (such as the post-inference workspace or Pending Modifications list).
/// </summary>
public interface IReviewSubmissionPromptService
{
    /// <summary>Raised whenever a caller asks to open the review submission consent dialog.</summary>
    event Action<ReviewSubmissionRequest>? OpenRequested;

    /// <summary>Requests opening the consent dialog for the given study snapshot.</summary>
    /// <param name="request">Study metadata, pre-anonymization hash, and optional anonymized PNG bytes.</param>
    void RequestOpen(ReviewSubmissionRequest request);

    /// <summary>
    /// Marks <paramref name="imageHash"/> as removed due to a successful review submission (not a user discard)
    /// so open workspaces preserve clinician edits when the annotation store fires <c>StoreChanged</c>.
    /// </summary>
    void MarkSubmitted(string imageHash);

    /// <summary>
    /// Returns <c>true</c> (and clears the marker) if <paramref name="imageHash"/> was just removed by a review submission.
    /// </summary>
    bool ConsumeSubmitted(string imageHash);

    /// <summary>
    /// Caches the verified-clean or redacted/cropped PNG bytes for a pre-anonymization <paramref name="imageHash"/>
    /// in memory so Pending Modifications never falls back to uploading un-redacted source file bytes.
    /// </summary>
    void SetDeidentifiedPng(string imageHash, byte[] pngBytes);

    /// <summary>
    /// Retrieves previously cached verified-clean or redacted/cropped PNG bytes for <paramref name="imageHash"/>,
    /// or <c>null</c> if the radiograph has not been verified clean / de-identified in this session.
    /// </summary>
    byte[]? GetDeidentifiedPng(string imageHash);
}

/// <summary>
/// Default in-memory implementation of <see cref="IReviewSubmissionPromptService"/>.
/// </summary>
public sealed class ReviewSubmissionPromptService : IReviewSubmissionPromptService
{
    private readonly Lock _lock = new();
    private readonly HashSet<string> _recentlySubmitted = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, byte[]> _deidentifiedPngs = new(StringComparer.OrdinalIgnoreCase);

    /// <inheritdoc />
    public event Action<ReviewSubmissionRequest>? OpenRequested;

    /// <inheritdoc />
    public void RequestOpen(ReviewSubmissionRequest request) => OpenRequested?.Invoke(request);

    /// <inheritdoc />
    public void MarkSubmitted(string imageHash)
    {
        if (string.IsNullOrWhiteSpace(imageHash)) return;
        lock (_lock)
        {
            _recentlySubmitted.Add(imageHash);
        }
    }

    /// <inheritdoc />
    public bool ConsumeSubmitted(string imageHash)
    {
        if (string.IsNullOrWhiteSpace(imageHash)) return false;
        lock (_lock)
        {
            return _recentlySubmitted.Remove(imageHash);
        }
    }

    /// <inheritdoc />
    public void SetDeidentifiedPng(string imageHash, byte[] pngBytes)
    {
        if (string.IsNullOrWhiteSpace(imageHash) || pngBytes.Length == 0) return;
        lock (_lock)
        {
            _deidentifiedPngs[imageHash] = pngBytes;
        }
    }

    /// <inheritdoc />
    public byte[]? GetDeidentifiedPng(string imageHash)
    {
        if (string.IsNullOrWhiteSpace(imageHash)) return null;
        lock (_lock)
        {
            return _deidentifiedPngs.TryGetValue(imageHash, out var bytes) ? bytes : null;
        }
    }
}
