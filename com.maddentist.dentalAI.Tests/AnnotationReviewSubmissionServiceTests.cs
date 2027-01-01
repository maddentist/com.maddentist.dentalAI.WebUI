using System.Net;
using System.Text;
using System.Text.Json;
using com.maddentist.dentalAI.SharedUI.Models;
using com.maddentist.dentalAI.SharedUI.Services;
using Xunit;

namespace com.maddentist.dentalAI.Tests;

/// <summary>
/// Unit tests for <see cref="AnnotationReviewSubmissionService"/> verifying explicit consent
/// enforcement and pre-anonymization hash deduplication.
/// </summary>
public sealed class AnnotationReviewSubmissionServiceTests
{
    private static readonly string SampleHash = new('a', 64);
    private static readonly byte[] SamplePng = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    private static RadiographRecord SampleRecord() => new(
        ImageHash: SampleHash,
        FileName: "panoramic.png",
        ImageWidth: 1000,
        ImageHeight: 500,
        UpdatedAt: DateTimeOffset.UtcNow,
        OriginalResults: [],
        Results: []);

    [Fact]
    public async Task SubmitForReviewAsync_WithoutConsent_MakesNoNetworkCalls()
    {
        int calls = 0;
        using var handler = new StubHandler(_ =>
        {
            calls++;
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        using var http = new HttpClient(handler);
        using var service = new AnnotationReviewSubmissionService(http, "https://review.test");

        var outcome = await service.SubmitForReviewAsync(SampleHash, SampleRecord(), SamplePng, consentConfirmed: false);

        Assert.False(outcome.Success);
        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task SubmitForReviewAsync_WhenUnknownWithoutPng_RequestsAnonymizedImage()
    {
        using var handler = new StubHandler(req =>
        {
            Assert.EndsWith("/api/submissions/check", req.RequestUri!.AbsolutePath);
            return JsonOk(new { known = false, imageId = (string?)null });
        });
        using var http = new HttpClient(handler);
        using var service = new AnnotationReviewSubmissionService(http, "https://review.test");

        var outcome = await service.SubmitForReviewAsync(SampleHash, SampleRecord(), anonymizedPngBytes: null, consentConfirmed: true);

        Assert.False(outcome.Success);
        Assert.True(outcome.NeedsAnonymizedImage);
    }

    [Fact]
    public async Task SubmitForReviewAsync_WhenKnown_SkipsImageUploadAndSubmitsAnnotationsOnly()
    {
        bool uploadedImagePart = false;
        using var handler = new StubHandler(req =>
        {
            if (req.RequestUri!.AbsolutePath.EndsWith("/api/submissions/check", StringComparison.Ordinal))
            {
                return JsonOk(new { known = true, imageId = "existing-img-1" });
            }

            if (req.Content is MultipartFormDataContent mp)
            {
                uploadedImagePart = mp.Any(part => part.Headers.ContentDisposition?.Name?.Trim('"') == "image");
            }

            return JsonCreated(new { submissionId = "sub-2", imageId = "existing-img-1", storedNewImage = false, status = "pending" });
        });
        using var http = new HttpClient(handler);
        using var service = new AnnotationReviewSubmissionService(http, "https://review.test");

        var outcome = await service.SubmitForReviewAsync(SampleHash, SampleRecord(), SamplePng, consentConfirmed: true);

        Assert.True(outcome.Success);
        Assert.False(outcome.StoredNewImage);
        Assert.False(uploadedImagePart);
        Assert.Equal("existing-img-1", outcome.ImageId);
    }

    [Fact]
    public async Task SubmitForReviewAsync_WhenUnknownWithPng_UploadsAnonymizedImage()
    {
        bool uploadedImagePart = false;
        using var handler = new StubHandler(req =>
        {
            if (req.RequestUri!.AbsolutePath.EndsWith("/api/submissions/check", StringComparison.Ordinal))
            {
                return JsonOk(new { known = false, imageId = (string?)null });
            }

            if (req.Content is MultipartFormDataContent mp)
            {
                uploadedImagePart = mp.Any(part => part.Headers.ContentDisposition?.Name?.Trim('"') == "image");
            }

            return JsonCreated(new { submissionId = "sub-1", imageId = "new-img-1", storedNewImage = true, status = "pending" });
        });
        using var http = new HttpClient(handler);
        using var service = new AnnotationReviewSubmissionService(http, "https://review.test");

        var outcome = await service.SubmitForReviewAsync(SampleHash, SampleRecord(), SamplePng, consentConfirmed: true);

        Assert.True(outcome.Success);
        Assert.True(outcome.StoredNewImage);
        Assert.True(uploadedImagePart);
        Assert.Equal("new-img-1", outcome.ImageId);
    }

    private static HttpResponseMessage JsonOk(object payload) =>
        new(HttpStatusCode.OK)
        {
            Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json")
        };

    private static HttpResponseMessage JsonCreated(object payload) =>
        new(HttpStatusCode.Created)
        {
            Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json")
        };

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }
}
