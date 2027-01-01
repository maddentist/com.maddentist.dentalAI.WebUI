using System.Text.Json;
using System.Text.Json.Serialization;
using com.maddentist.dentalAI.SharedUI.Helpers;

namespace com.maddentist.dentalAI.SharedUI.Services;

/// <summary>
/// Default <see cref="IGitHubContributorsService"/> implementation querying GitHub's public REST
/// Contributors API across DentalAI's repositories with bounded timeout, session caching, and
/// graceful offline/private-repo fallback.
/// </summary>
public sealed class GitHubContributorsService : IGitHubContributorsService, IDisposable
{
    /// <summary>Maximum time to wait for GitHub API responses before falling back gracefully.</summary>
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(8);

    /// <summary>Shared JSON serializer options for parsing GitHub REST contributor payloads.</summary>
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    /// <summary>HTTP client used to invoke the GitHub REST Contributors API.</summary>
    private readonly HttpClient _httpClient;

    /// <summary>True when this service created and owns <see cref="_httpClient"/>.</summary>
    private readonly bool _ownsHttpClient;

    /// <summary>Session-cached contributor list populated once at least one GitHub repo responds successfully.</summary>
    private IReadOnlyList<ContributorEntry>? _cachedContributors;

    /// <summary>
    /// Minimal DTO matching only the anonymous public fields of GitHub's <c>/contributors</c> endpoint.
    /// </summary>
    private sealed class GitHubContributorDto
    {
        /// <summary>Public GitHub username (pseudo).</summary>
        [JsonPropertyName("login")]
        public string? Login { get; init; }

        /// <summary>Public GitHub profile URL.</summary>
        [JsonPropertyName("html_url")]
        public string? HtmlUrl { get; init; }

        /// <summary>Commit count attributed by GitHub.</summary>
        [JsonPropertyName("contributions")]
        public int Contributions { get; init; }

        /// <summary>GitHub account type (e.g., <c>"User"</c> or <c>"Bot"</c>).</summary>
        [JsonPropertyName("type")]
        public string? Type { get; init; }
    }

    /// <summary>
    /// Initializes a new <see cref="GitHubContributorsService"/> with a self-managed <see cref="HttpClient"/>
    /// (used on WinUI where no shared <see cref="HttpClient"/> is registered in DI).
    /// </summary>
    public GitHubContributorsService()
        : this(new HttpClient(), ownsHttpClient: true)
    {
    }

    /// <summary>
    /// Initializes a new <see cref="GitHubContributorsService"/> using an externally supplied <see cref="HttpClient"/>
    /// (used in Blazor WebAssembly DI and xUnit tests).
    /// </summary>
    /// <param name="httpClient">HTTP client for outbound GitHub API requests.</param>
    public GitHubContributorsService(HttpClient httpClient)
        : this(httpClient, ownsHttpClient: false)
    {
    }

    /// <summary>Internal constructor capturing ownership semantics for <see cref="Dispose"/>.</summary>
    private GitHubContributorsService(HttpClient httpClient, bool ownsHttpClient)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        _httpClient = httpClient;
        _ownsHttpClient = ownsHttpClient;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<ContributorEntry>> GetContributorsAsync(CancellationToken cancellationToken = default)
    {
        if (_cachedContributors is not null)
        {
            return _cachedContributors;
        }

        // Query all DentalAI repositories concurrently within a bounded timeout.
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(RequestTimeout);

        var tasks = ContributorCatalog.GitHubRepositories
            .Select(repo => FetchRepoContributorsAsync(repo, timeoutCts.Token))
            .ToArray();

        var results = await Task.WhenAll(tasks);

        // Propagate explicit caller cancellation without treating it as an offline fallback.
        cancellationToken.ThrowIfCancellationRequested();

        var anySucceeded = results.Any(r => r.Succeeded);
        if (!anySucceeded)
        {
            // Offline, rate-limited, or private repos: return guaranteed lead author fallback without caching failure.
            return ContributorCatalog.FallbackContributors;
        }

        var merged = ContributorCatalog.MergeAndSort(results.SelectMany(r => r.Items));
        _cachedContributors = merged;
        return merged;
    }

    /// <summary>
    /// Fetches the public contributors array for a single <see cref="GitHubRepositoryTarget"/> from GitHub's REST API,
    /// tagging every returned record with the repository's <see cref="ContributorArea"/> (AI or UI).
    /// </summary>
    /// <param name="target">Repository slug and associated AI/UI contribution area.</param>
    /// <param name="cancellationToken">Linked timeout/caller cancellation token.</param>
    /// <returns>A tuple indicating whether the request succeeded and any parsed contributor records.</returns>
    private async Task<(bool Succeeded, IReadOnlyList<RawGitHubContributor> Items)> FetchRepoContributorsAsync(
        GitHubRepositoryTarget target,
        CancellationToken cancellationToken)
    {
        var url = $"https://api.github.com/repos/{target.Slug}/contributors?per_page=100";
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Accept.ParseAdd("application/vnd.github+json");

        // GitHub's REST API requires a User-Agent header on desktop/server clients;
        // browsers supply their own User-Agent automatically and disallow overriding it.
        if (!OperatingSystem.IsBrowser())
        {
            request.Headers.UserAgent.ParseAdd("DentalAI");
        }

        try
        {
            using var response = await _httpClient.SendAsync(request, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                return (false, []);
            }

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            var dtos = await JsonSerializer.DeserializeAsync<List<GitHubContributorDto>>(
                stream,
                JsonOptions,
                cancellationToken);

            if (dtos is null)
            {
                return (true, []);
            }

            var mapped = dtos
                .Select(d => new RawGitHubContributor(d.Login, d.HtmlUrl, d.Contributions, d.Type, target.Area))
                .ToArray();

            return (true, mapped);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or OperationCanceledException or JsonException or InvalidOperationException)
        {
            DentalExceptionTelemetry.RecordWarning(nameof(GitHubContributorsService), "fetch_contributors", ex);
            return (false, []);
        }
    }

    /// <summary>Disposes the owned <see cref="HttpClient"/> when created via the parameterless constructor.</summary>
    public void Dispose()
    {
        if (_ownsHttpClient)
        {
            _httpClient.Dispose();
        }
    }
}
