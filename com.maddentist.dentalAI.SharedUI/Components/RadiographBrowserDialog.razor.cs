using com.maddentist.dentalAI.SharedUI.Models;
using com.maddentist.dentalAI.SharedUI.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;

namespace com.maddentist.dentalAI.SharedUI.Components;

public partial class RadiographBrowserDialog
{
    private const int MaxConcurrentDecodes = 3;
    private const int MaxCachedThumbnails = 600;

    [Parameter]
    public bool IsOpen { get; set; }

    [Parameter]
    public EventCallback<bool> IsOpenChanged { get; set; }

    [Parameter]
    public EventCallback<PickedRadiograph> OnImageSelected { get; set; }

    [Parameter]
    public bool ShowSingleFileFallback { get; set; }

    [Parameter]
    public EventCallback OnRequestSystemPicker { get; set; }

    [Parameter]
    public string? SingleFileInputId { get; set; }

    private ElementReference _bodyRef;
    private DotNetObjectReference<RadiographBrowserDialog>? _dotNetRef;
    private IJSObjectReference? _thumbObserver;
    private bool _wasOpen;
    private bool _supported = true;
    private bool _loading;
    private bool _openingFile;
    private bool _gridView = true;
    private string _searchQuery = string.Empty;
    private string? _error;
    private IReadOnlyList<BrowserBreadcrumb> _quickLocations = [];
    private BrowserLocation? _location;

    // LRU compressed thumbnail cache (tiny ~8 KB JPEG / blob URLs; keeps scroll-back instant)
    private readonly Dictionary<string, LinkedListNode<(string Path, string? Url)>> _thumbCache =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly LinkedList<(string Path, string? Url)> _thumbLru = new();

    // Currently visible cards (only visible cards mount <img> tags so off-screen bitmaps stay unloaded)
    private readonly HashSet<string> _visiblePaths = new(StringComparer.OrdinalIgnoreCase);

    // LIFO viewport-priority decode queue: newest visible cards decode first; off-screen items drop immediately
    private readonly LinkedList<string> _decodeQueue = new();
    private readonly Dictionary<string, LinkedListNode<string>> _queuedNodes =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _inFlight = new(StringComparer.OrdinalIgnoreCase);
    private int _activeWorkers;
    private CancellationTokenSource? _thumbCts;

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

    protected override void OnInitialized() => L.LanguageChanged += OnLanguageChanged;

    private async void OnLanguageChanged()
    {
        if (IsOpen)
        {
            _quickLocations = await BrowserService.GetQuickLocationsAsync();
        }
        await InvokeAsync(StateHasChanged);
    }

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

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (IsOpen && _thumbObserver is null)
        {
            await AttachThumbnailObserverAsync();
        }
    }

    private async Task AttachThumbnailObserverAsync()
    {
        try
        {
            _dotNetRef ??= DotNetObjectReference.Create(this);
            _thumbObserver = await JS.InvokeAsync<IJSObjectReference?>(
                "fileBrowserInterop.observeThumbnails", _bodyRef, _dotNetRef);
        }
        catch (JSException)
        {
            // Observer setup is best-effort
        }
    }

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
                // Ignore during shutdown
            }
            _thumbObserver = null;
        }
    }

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
            _error = ex.Message;
        }
        finally
        {
            _loading = false;
        }
    }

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
            _error = ex.Message;
        }
        finally
        {
            _loading = false;
        }
    }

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
            _error = ex.Message;
        }
        finally
        {
            _loading = false;
        }
    }

    private Task GoUpAsync() =>
        _location is { CanGoUp: true, ParentPath: not null }
            ? NavigateToAsync(_location.ParentPath)
            : Task.CompletedTask;

    private void SetLocation(BrowserLocation location)
    {
        ResetVisibilityAndQueue();
        _thumbCts = new CancellationTokenSource();
        _location = location;
    }

    [JSInvokable]
    public void OnThumbnailsVisibilityChanged(string[] entered, string[] left)
    {
        if (!IsOpen || !_gridView) return;

        bool uiChanged = false;

        foreach (var path in left)
        {
            if (_visiblePaths.Remove(path))
            {
                // If it had an <img> mounted, unmount it to free the decoded GPU bitmap
                if (_thumbCache.ContainsKey(path))
                {
                    uiChanged = true;
                }
            }

            // Drop from decode queue immediately if it scrolled out before decoding started
            if (_queuedNodes.Remove(path, out var node))
            {
                _decodeQueue.Remove(node);
            }
        }

        foreach (var path in entered)
        {
            if (string.IsNullOrEmpty(path)) continue;

            if (_visiblePaths.Add(path))
            {
                if (_thumbCache.TryGetValue(path, out var cachedNode))
                {
                    // Refresh LRU recency & re-mount immediately from compressed cache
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

    private void EnqueueDecode(string path)
    {
        if (_inFlight.Contains(path) || _thumbCache.ContainsKey(path)) return;

        if (_queuedNodes.TryGetValue(path, out var existing))
        {
            _decodeQueue.Remove(existing);
            _decodeQueue.AddFirst(existing);
            return;
        }

        // LIFO: prioritize items the user just scrolled to
        var node = _decodeQueue.AddFirst(path);
        _queuedNodes[path] = node;
    }

    private void PumpDecodeWorkers()
    {
        var ct = _thumbCts?.Token ?? CancellationToken.None;
        while (_activeWorkers < MaxConcurrentDecodes && _decodeQueue.Count > 0 && !ct.IsCancellationRequested)
        {
            _activeWorkers++;
            _ = RunDecodeWorkerAsync(ct);
        }
    }

    private async Task RunDecodeWorkerAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested && _decodeQueue.First is { } nextNode)
            {
                var path = nextNode.Value;
                _decodeQueue.RemoveFirst();
                _queuedNodes.Remove(path);

                // Skip anything that scrolled out of view while waiting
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

    private void ClearThumbCache()
    {
        _thumbCache.Clear();
        _thumbLru.Clear();
    }

    private string? GetVisibleThumb(string path)
    {
        if (!_visiblePaths.Contains(path)) return null;
        return _thumbCache.TryGetValue(path, out var node) ? node.Value.Url : null;
    }

    private void ToggleViewMode()
    {
        _gridView = !_gridView;
        if (!_gridView)
        {
            ResetVisibilityAndQueue();
            _thumbCts = new CancellationTokenSource();
        }
    }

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
            _error = ex.Message;
        }
        finally
        {
            _openingFile = false;
        }
    }

    private async Task TriggerSystemPickerAsync()
    {
        await CloseAsync();
        await OnRequestSystemPicker.InvokeAsync();
    }

    private async Task CloseAsync()
    {
        await TeardownThumbnailObserverAsync();
        ResetVisibilityAndQueue();
        await IsOpenChanged.InvokeAsync(false);
    }

    private Task OnKeyDown(KeyboardEventArgs e) =>
        e.Key == "Escape" ? CloseAsync() : Task.CompletedTask;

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

    private static string FormatSize(long bytes) => bytes switch
    {
        >= 1024 * 1024 => $"{bytes / (1024.0 * 1024.0):0.1} MB",
        >= 1024 => $"{bytes / 1024.0:0} KB",
        _ => $"{bytes} B"
    };

    public async ValueTask DisposeAsync()
    {
        L.LanguageChanged -= OnLanguageChanged;
        await TeardownThumbnailObserverAsync();
        ResetVisibilityAndQueue();
        _dotNetRef?.Dispose();
    }
}
