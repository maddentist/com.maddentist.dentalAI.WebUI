using com.maddentist.dentalAI.SharedUI.Models;
using com.maddentist.dentalAI.SharedUI.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;

namespace com.maddentist.dentalAI.SharedUI.Components;

/// <summary>
/// Code-behind for the custom in-app Material 3 radiograph file browser (<c>RadiographBrowserDialog.razor</c>).
/// Uses a JS <c>IntersectionObserver</c> (<c>fileBrowserInterop.observeThumbnails</c>), a LIFO viewport-priority
/// decode queue (3 concurrent workers), off-screen <c>&lt;img&gt;</c> unmounting, and a bounded LRU cache of
/// compressed thumbnail URLs so directories containing 500+ large panoramic PNGs scroll smoothly without
/// exhausting browser or WebView2 GPU bitmap memory.
/// </summary>
public partial class RadiographBrowserDialog
{
    /// <summary>Maximum number of concurrent thumbnail decode operations (keeps UI responsive during fast scrolling).</summary>
    private const int MaxConcurrentDecodes = 3;

    /// <summary>Maximum compressed thumbnail URLs retained in the in-memory LRU cache (~8 KB each).</summary>
    private const int MaxCachedThumbnails = 600;

    /// <summary>Two-way bound visibility flag controlling whether the modal dialog is open.</summary>
    [Parameter]
    public bool IsOpen { get; set; }

    /// <summary>EventCallback invoked to close the dialog via two-way binding.</summary>
    [Parameter]
    public EventCallback<bool> IsOpenChanged { get; set; }

    /// <summary>EventCallback invoked with the loaded <see cref="PickedRadiograph"/> once the user selects an image.</summary>
    [Parameter]
    public EventCallback<PickedRadiograph> OnImageSelected { get; set; }

    /// <summary>When true (WinUI), renders a button that triggers the host's native single-file OS picker fallback.</summary>
    [Parameter]
    public bool ShowSingleFileFallback { get; set; }

    /// <summary>EventCallback invoked when the user clicks the native single-file picker fallback button.</summary>
    [Parameter]
    public EventCallback OnRequestSystemPicker { get; set; }

    /// <summary>Element ID of the hidden HTML <c>&lt;input type="file"&gt;</c> used as single-file fallback on WebAssembly.</summary>
    [Parameter]
    public string? SingleFileInputId { get; set; }

    /// <summary>Reference to the scrollable <c>.browser-body</c> container observed by <c>IntersectionObserver</c>.</summary>
    private ElementReference _bodyRef;

    /// <summary>Managed callback reference passed to <c>fileBrowserInterop.observeThumbnails</c>.</summary>
    private DotNetObjectReference<RadiographBrowserDialog>? _dotNetRef;

    /// <summary>Disposable JS handle for the active <c>IntersectionObserver</c> + <c>MutationObserver</c>.</summary>
    private IJSObjectReference? _thumbObserver;

    /// <summary>Tracks prior <see cref="IsOpen"/> state to detect open/close transitions in <see cref="OnParametersSetAsync"/>.</summary>
    private bool _wasOpen;

    /// <summary>False when the host browser does not support the File System Access API.</summary>
    private bool _supported = true;

    /// <summary>True while enumerating a directory or authorizing a root folder.</summary>
    private bool _loading;

    /// <summary>True while reading full radiograph bytes after the user clicks an image card.</summary>
    private bool _openingFile;

    /// <summary>True for thumbnail grid view; false for compact list view (which skips thumbnail decoding).</summary>
    private bool _gridView = true;

    /// <summary>Live case-insensitive filename search filter typed into the dialog's search box.</summary>
    private string _searchQuery = string.Empty;

    /// <summary>Error banner message shown if folder enumeration or image reading fails.</summary>
    private string? _error;

    /// <summary>Quick-access location chips (e.g., Pictures, Downloads, local drives on WinUI).</summary>
    private IReadOnlyList<BrowserBreadcrumb> _quickLocations = [];

    /// <summary>Current directory snapshot (path, breadcrumbs, and entries), or <c>null</c> before choosing a root folder.</summary>
    private BrowserLocation? _location;

    /// <summary>O(1) map from image path to its node in <see cref="_thumbLru"/>.</summary>
    private readonly Dictionary<string, LinkedListNode<(string Path, string? Url)>> _thumbCache =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Doubly-linked LRU list of compressed thumbnail URLs (head = most recently viewed, tail = eviction candidate).</summary>
    private readonly LinkedList<(string Path, string? Url)> _thumbLru = new();

    /// <summary>
    /// Set of image paths currently intersecting the scroll viewport (plus 320px preload margin).
    /// Only paths present in this set mount <c>&lt;img&gt;</c> tags so off-screen decoded GPU bitmaps are freed.
    /// </summary>
    private readonly HashSet<string> _visiblePaths = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// LIFO (stack-ordered) queue of visible image paths awaiting thumbnail generation.
    /// Newest visible items decode first, and items that scroll off-screen before starting are dropped immediately.
    /// </summary>
    private readonly LinkedList<string> _decodeQueue = new();

    /// <summary>O(1) lookup from queued path to its node in <see cref="_decodeQueue"/> for instant removal/promotion.</summary>
    private readonly Dictionary<string, LinkedListNode<string>> _queuedNodes =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Set of image paths currently being decoded by active background workers (prevents duplicate work).</summary>
    private readonly HashSet<string> _inFlight = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Count of active thumbnail decode worker loops (capped at <see cref="MaxConcurrentDecodes"/>).</summary>
    private int _activeWorkers;

    /// <summary>Cancellation source tripped whenever navigating folders, switching view mode, or closing the dialog.</summary>
    private CancellationTokenSource? _thumbCts;

    /// <summary>Set to true on disposal so late async callbacks do not touch disposed component state.</summary>
    private bool _disposed;

    /// <summary>Entries in <see cref="_location"/> filtered by <see cref="_searchQuery"/>.</summary>
    private IEnumerable<BrowserEntry> FilteredEntries
    {
        get
        {
            if (_location is null) return [];
            if (string.IsNullOrWhiteSpace(_searchQuery)) return _location.Entries;
            var q = _searchQuery.Trim();
            return _location.Entries.Where(e => e.Name.Contains(q, StringComparison.OrdinalIgnoreCase));
        }
    }

    /// <summary>Subscribes to UI language changes so localized quick-location labels refresh live.</summary>
    protected override void OnInitialized() => L.LanguageChanged += OnLanguageChanged;

    /// <summary>Refreshes localized quick-access folder labels (Pictures, Downloads, etc.) when language changes.</summary>
    private void OnLanguageChanged() => _ = InvokeAsync(RefreshQuickLocationsAsync);

    /// <summary>Reloads localized quick-access locations safely on the Blazor synchronization context.</summary>
    private async Task RefreshQuickLocationsAsync()
    {
        if (_disposed) return;
        try
        {
            if (IsOpen)
            {
                _quickLocations = await BrowserService.GetQuickLocationsAsync();
            }
            if (!_disposed)
            {
                StateHasChanged();
            }
        }
        catch (Exception ex)
        {
            DentalExceptionTelemetry.RecordWarning(nameof(RadiographBrowserDialog), "language_refresh", ex);
            // Ignore transient refresh failures on language switch.
        }
    }

    /// <summary>
    /// Detects open/close transitions on <see cref="IsOpen"/> to load the initial folder when opened
    /// and tear down observers/queues immediately when closed.
    /// </summary>
    protected override async Task OnParametersSetAsync()
    {
        if (IsOpen && !_wasOpen)
        {
            _wasOpen = true;
            await InitializeBrowserAsync();
        }
        else if (!IsOpen && _wasOpen)
        {
            _wasOpen = false;
            await TeardownThumbnailObserverAsync();
            ResetVisibilityAndQueue();
        }
    }

    /// <summary>Attaches the viewport <c>IntersectionObserver</c> once the open dialog body is rendered in the DOM.</summary>
    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (IsOpen && _thumbObserver is null)
        {
            await AttachThumbnailObserverAsync();
        }
    }

    /// <summary>Starts JS visibility tracking on <see cref="_bodyRef"/> for lazy thumbnail decoding.</summary>
    private async Task AttachThumbnailObserverAsync()
    {
        try
        {
            _dotNetRef ??= DotNetObjectReference.Create(this);
            _thumbObserver = await JS.InvokeAsync<IJSObjectReference?>(
                "fileBrowserInterop.observeThumbnails", _bodyRef, _dotNetRef);
        }
        catch (JSException ex)
        {
            DentalExceptionTelemetry.RecordWarning(nameof(RadiographBrowserDialog), "observer_setup", ex);
            // Observer setup is best-effort.
        }
    }

    /// <summary>Disconnects and disposes the JS <c>IntersectionObserver</c> handle.</summary>
    private async Task TeardownThumbnailObserverAsync()
    {
        if (_thumbObserver is not null)
        {
            try
            {
                await _thumbObserver.InvokeVoidAsync("dispose");
                await _thumbObserver.DisposeAsync();
            }
            catch (JSException)
            {
                // Ignore during shutdown.
            }
            _thumbObserver = null;
        }
    }

    /// <summary>Queries host support, loads quick locations, and restores the remembered folder.</summary>
    private async Task InitializeBrowserAsync()
    {
        _error = null;
        _searchQuery = string.Empty;
        _loading = true;

        try
        {
            _supported = await BrowserService.IsSupportedAsync();
            _quickLocations = await BrowserService.GetQuickLocationsAsync();

            if (_supported)
            {
                var initial = await BrowserService.OpenInitialAsync();
                if (initial is not null)
                {
                    SetLocation(initial);
                }
            }
        }
        catch (Exception ex)
        {
            DentalExceptionTelemetry.RecordError(nameof(RadiographBrowserDialog), "browser_operation", ex);
            _error = ex.Message;
        }
        finally
        {
            _loading = false;
        }
    }

    /// <summary>Prompts the user to authorize a new root folder (Web) and clears stale cached thumbnails.</summary>
    private async Task ChooseFolderAsync()
    {
        _error = null;
        _loading = true;

        try
        {
            var loc = await BrowserService.ChooseRootFolderAsync();
            if (loc is not null)
            {
                ClearThumbCache();
                SetLocation(loc);
            }
        }
        catch (Exception ex)
        {
            DentalExceptionTelemetry.RecordError(nameof(RadiographBrowserDialog), "browser_operation", ex);
            _error = ex.Message;
        }
        finally
        {
            _loading = false;
        }
    }

    /// <summary>Navigates into a subfolder or quick location and resets the search filter.</summary>
    private async Task NavigateToAsync(string path)
    {
        _error = null;
        _searchQuery = string.Empty;
        _loading = true;

        try
        {
            var loc = await BrowserService.NavigateAsync(path);
            SetLocation(loc);
        }
        catch (Exception ex)
        {
            DentalExceptionTelemetry.RecordError(nameof(RadiographBrowserDialog), "browser_operation", ex);
            _error = ex.Message;
        }
        finally
        {
            _loading = false;
        }
    }

    /// <summary>Navigates up one directory level when a parent directory is available.</summary>
    private Task GoUpAsync() =>
        _location is { CanGoUp: true, ParentPath: not null }
            ? NavigateToAsync(_location.ParentPath)
            : Task.CompletedTask;

    /// <summary>Applies a new directory snapshot and cancels any pending thumbnail decodes from the previous folder.</summary>
    private void SetLocation(BrowserLocation location)
    {
        ResetVisibilityAndQueue();
        _thumbCts = new CancellationTokenSource();
        _location = location;
    }

    /// <summary>
    /// JS callback invoked by <c>fileBrowserInterop.observeThumbnails</c> with batches of image cards
    /// entering or leaving the viewport. Unmounts off-screen <c>&lt;img&gt;</c> tags, drops queued off-screen
    /// decodes, re-mounts cached thumbnails immediately, and pumps LIFO workers for newly visible cards.
    /// </summary>
    [JSInvokable]
    public void OnThumbnailsVisibilityChanged(string[] entered, string[] left)
    {
        if (!IsOpen || !_gridView) return;

        bool uiChanged = false;

        // Step 1: Process cards leaving the viewport — unmount <img> tags and cancel unstarted decodes.
        foreach (var path in left)
        {
            if (_visiblePaths.Remove(path))
            {
                if (_thumbCache.ContainsKey(path))
                {
                    uiChanged = true;
                }
            }

            if (_queuedNodes.Remove(path, out var node))
            {
                _decodeQueue.Remove(node);
            }
        }

        // Step 2: Process cards entering the viewport — promote cached hits or enqueue for LIFO decode.
        foreach (var path in entered)
        {
            if (string.IsNullOrEmpty(path)) continue;

            if (_visiblePaths.Add(path))
            {
                if (_thumbCache.TryGetValue(path, out var cachedNode))
                {
                    // Refresh LRU recency & re-mount immediately from compressed cache.
                    _thumbLru.Remove(cachedNode);
                    _thumbLru.AddFirst(cachedNode);
                    if (cachedNode.Value.Url is not null)
                    {
                        uiChanged = true;
                    }
                    continue;
                }

                EnqueueDecode(path);
            }
        }

        if (uiChanged)
        {
            StateHasChanged();
        }

        PumpDecodeWorkers();
    }

    /// <summary>Pushes an uncached visible image path to the front (LIFO) of <see cref="_decodeQueue"/>.</summary>
    private void EnqueueDecode(string path)
    {
        if (_inFlight.Contains(path) || _thumbCache.ContainsKey(path)) return;

        if (_queuedNodes.TryGetValue(path, out var existing))
        {
            _decodeQueue.Remove(existing);
            _decodeQueue.AddFirst(existing);
            return;
        }

        var node = _decodeQueue.AddFirst(path);
        _queuedNodes[path] = node;
    }

    /// <summary>Spawns up to <see cref="MaxConcurrentDecodes"/> worker tasks while queued items remain.</summary>
    private void PumpDecodeWorkers()
    {
        var ct = _thumbCts?.Token ?? CancellationToken.None;
        while (_activeWorkers < MaxConcurrentDecodes && _decodeQueue.Count > 0 && !ct.IsCancellationRequested)
        {
            _activeWorkers++;
            _ = RunDecodeWorkerAsync(ct);
        }
    }

    /// <summary>
    /// Worker loop popping the most recently visible path from <see cref="_decodeQueue"/>,
    /// requesting a thumbnail from <c>BrowserService</c>, caching the result, and re-rendering if still visible.
    /// </summary>
    private async Task RunDecodeWorkerAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested && _decodeQueue.First is { } nextNode)
            {
                var path = nextNode.Value;
                _decodeQueue.RemoveFirst();
                _queuedNodes.Remove(path);

                // Skip anything that already scrolled out of view while waiting in the queue.
                if (!_visiblePaths.Contains(path) || _thumbCache.ContainsKey(path))
                {
                    continue;
                }

                _inFlight.Add(path);
                try
                {
                    var url = await BrowserService.GetThumbnailDataUrlAsync(path);
                    if (ct.IsCancellationRequested) return;

                    PutThumbCache(path, url);
                    if (_visiblePaths.Contains(path) && url is not null)
                    {
                        await InvokeAsync(StateHasChanged);
                    }
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                finally
                {
                    _inFlight.Remove(path);
                }
            }
        }
        finally
        {
            _activeWorkers--;
        }
    }

    /// <summary>Inserts or updates a thumbnail URL in the bounded LRU cache, evicting the oldest entry if full.</summary>
    private void PutThumbCache(string path, string? url)
    {
        if (_thumbCache.TryGetValue(path, out var existing))
        {
            _thumbLru.Remove(existing);
            existing.Value = (path, url);
            _thumbLru.AddFirst(existing);
            return;
        }

        var node = _thumbLru.AddFirst((path, url));
        _thumbCache[path] = node;

        while (_thumbCache.Count > MaxCachedThumbnails && _thumbLru.Last is { } oldest)
        {
            _thumbCache.Remove(oldest.Value.Path);
            _thumbLru.RemoveLast();
        }
    }

    /// <summary>Clears the in-memory thumbnail URL cache.</summary>
    private void ClearThumbCache()
    {
        _thumbCache.Clear();
        _thumbLru.Clear();
    }

    /// <summary>
    /// Returns the cached thumbnail URL only if <paramref name="path"/> is currently visible in the viewport;
    /// returns <c>null</c> for off-screen cards so Blazor unmounts their <c>&lt;img&gt;</c> element.
    /// </summary>
    private string? GetVisibleThumb(string path)
    {
        if (!_visiblePaths.Contains(path)) return null;
        return _thumbCache.TryGetValue(path, out var node) ? node.Value.Url : null;
    }

    /// <summary>Switches between thumbnail grid view and compact list view.</summary>
    private void ToggleViewMode()
    {
        _gridView = !_gridView;
        if (!_gridView)
        {
            ResetVisibilityAndQueue();
            _thumbCts = new CancellationTokenSource();
        }
    }

    /// <summary>Reads the selected radiograph file bytes, closes the dialog, and emits <see cref="OnImageSelected"/>.</summary>
    private async Task SelectImageAsync(BrowserEntry entry)
    {
        _openingFile = true;
        _error = null;

        try
        {
            var picked = await BrowserService.ReadImageAsync(entry.Path);
            if (picked is not null)
            {
                await TeardownThumbnailObserverAsync();
                ResetVisibilityAndQueue();
                await IsOpenChanged.InvokeAsync(false);
                await OnImageSelected.InvokeAsync(picked);
            }
        }
        catch (Exception ex)
        {
            DentalExceptionTelemetry.RecordError(nameof(RadiographBrowserDialog), "browser_operation", ex);
            _error = ex.Message;
        }
        finally
        {
            _openingFile = false;
        }
    }

    /// <summary>Closes the in-app browser and launches the host's native single-file picker.</summary>
    private async Task TriggerSystemPickerAsync()
    {
        await CloseAsync();
        await OnRequestSystemPicker.InvokeAsync();
    }

    /// <summary>Tears down observers/queues and notifies the parent to close the dialog.</summary>
    private async Task CloseAsync()
    {
        await TeardownThumbnailObserverAsync();
        ResetVisibilityAndQueue();
        await IsOpenChanged.InvokeAsync(false);
    }

    /// <summary>Closes the dialog when the user presses Escape.</summary>
    private Task OnKeyDown(KeyboardEventArgs e) =>
        e.Key == "Escape" ? CloseAsync() : Task.CompletedTask;

    /// <summary>Cancels active thumbnail decode tasks and clears visibility/queue tracking collections.</summary>
    private void ResetVisibilityAndQueue()
    {
        _thumbCts?.Cancel();
        _thumbCts?.Dispose();
        _thumbCts = null;
        _visiblePaths.Clear();
        _decodeQueue.Clear();
        _queuedNodes.Clear();
        _inFlight.Clear();
    }

    /// <summary>Formats a byte count into a human-readable file size label (B, KB, or MB).</summary>
    private static string FormatSize(long bytes) => bytes switch
    {
        >= 1024 * 1024 => $"{bytes / (1024.0 * 1024.0):0.1} MB",
        >= 1024 => $"{bytes / 1024.0:0} KB",
        _ => $"{bytes} B"
    };

    /// <summary>Unsubscribes events and releases the JS observer and managed callback handle.</summary>
    public async ValueTask DisposeAsync()
    {
        _disposed = true;
        L.LanguageChanged -= OnLanguageChanged;
        await TeardownThumbnailObserverAsync();
        ResetVisibilityAndQueue();
        _dotNetRef?.Dispose();
        GC.SuppressFinalize(this);
    }
}
