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
}

/// <summary>
/// Default in-memory implementation of <see cref="IReviewSubmissionPromptService"/>.
/// </summary>
public sealed class ReviewSubmissionPromptService : IReviewSubmissionPromptService
{
    /// <inheritdoc />
    public event Action<ReviewSubmissionRequest>? OpenRequested;

    /// <inheritdoc />
    public void RequestOpen(ReviewSubmissionRequest request) => OpenRequested?.Invoke(request);
}
